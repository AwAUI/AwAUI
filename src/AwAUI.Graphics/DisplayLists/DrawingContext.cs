using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;

namespace AwAUI.Graphics;

/// <summary>
/// 录制 API（design/02 的接缝①）。所有绘制都被编码成 <see cref="DisplayList"/>；
/// 这里不做任何光栅化。不是线程安全的，一次录制只在一个线程上进行。
/// </summary>
public sealed partial class DrawingContext : IDisposable
{
    enum Storage : byte { Pooled, Frame, Retained }
    Storage _storage;
    DisplayList? _frameShell;
    byte[] _buffer;
    int _length;
    int _commandCount;
    readonly List<object> _resources = new();
    object[]?[]? _spareFrameTables;
    Dictionary<object, int>? _resourceIndex;

    // 用于计算保守包围盒的状态（不影响编码）
    const byte StateFlagLayer = 1;
    const byte StateFlagVisualSlot = 2;
    const byte StateFlagHasLayerState = 4;
    const byte StateCtmIdentity = 0;
    const byte StateCtmTranslation = 1 << 3;
    const byte StateCtmScaleTranslate = 2 << 3;
    const byte StateCtmGeneral = 3 << 3;
    const byte StateCtmMask = 3 << 3;

    readonly Stack<State> _stack = new();
    Stack<LayerState>? _layerStates;
    State _state = new(Matrix3x2.Identity, null, 0);
    Rect _bounds = Rect.Empty;
    bool _hasBackdrop;
    bool _hasVisualSlot;
    int _backdropCount;
    bool _finished;

    struct State
    {
        public State(Matrix3x2 ctm, Rect? clip, byte flags)
        {
            Ctm = ctm; Clip = clip; Flags = flags;
        }
        public Matrix3x2 Ctm;
        public Rect? Clip;       // 根坐标系下的裁剪包围盒
        public byte Flags;
        public readonly bool IsLayer => (Flags & StateFlagLayer) != 0;
        public readonly bool IsVisualSlot => (Flags & StateFlagVisualSlot) != 0;
        public readonly bool HasLayerState => (Flags & StateFlagHasLayerState) != 0;
    }

    readonly struct LayerState
    {
        public LayerState(Filter? filter, Rect outerBounds, Rect? outerClip, Matrix4x4? perspective)
        {
            Filter = filter; OuterBounds = outerBounds; OuterClip = outerClip; Perspective = perspective;
        }
        /// <summary>带滤镜的图层：组内容的包围盒单独累计，弹出时按滤镜外扩、与外层裁剪求交后并入 <see cref="OuterBounds"/>。</summary>
        public Filter? Filter { get; }
        public Rect OuterBounds { get; }
        public Rect? OuterClip { get; }
        /// <summary>透视图层（<see cref="DrawOp.PushPerspectiveLayer"/>）的 4×4 局部投影变换。</summary>
        public Matrix4x4? Perspective { get; }
    }

    public DrawingContext(int initialCapacity = 256)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(64, initialCapacity));
    }

    /// <summary>当前变换（相对录制根）。</summary>
    public Matrix3x2 CurrentTransform => _state.Ctm;

    /// <summary>当前 Save/PushLayer 嵌套深度。</summary>
    public int Depth => _stack.Count;

    /// <summary>当前已写入的命令字节数（用于在录制过程中记录层边界区间 <c>[startByte, endByte)</c>）。</summary>
    public int CommandByteLength => _length;

    /// <summary>当前已录制的 <see cref="DrawOp.DrawBackdrop"/> 命令数（用于增量绘制登记背景滤镜脏区）。</summary>
    public int BackdropCommandCount => _backdropCount;

    /// <summary>
    /// 开始一段子作用域的绘制包围盒追踪（供框架追踪未裁剪自绘表面的越界墨迹使用）：
    /// 保存外层已累计的包围盒并将当前包围盒清空，需与 <see cref="EndBoundsCapture"/> 配对调用。
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Rect BeginBoundsCapture()
    {
        var saved = _bounds;
        _bounds = Rect.Empty;
        return saved;
    }

    /// <summary>
    /// 结束与 <see cref="BeginBoundsCapture"/> 配对的包围盒追踪：将本次子作用域绘制的包围盒并回外层包围盒，
    /// 并返回子作用域内绘制命令在当前录制根坐标系下的保守包围盒。
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Rect EndBoundsCapture(Rect savedOuterBounds)
    {
        var captured = _bounds;
        _bounds = savedOuterBounds.Union(captured);
        return captured;
    }

    // ---------------------------------------------------------------- 状态

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Save()
    {
        _stack.Push(_state);
        _state = new State(_state.Ctm, _state.Clip, (byte)(_state.Flags & StateCtmMask));
        WriteEmpty(DrawOp.Save);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Restore()
    {
        if (_stack.Count == 0) throw new InvalidOperationException("Restore without matching Save.");
        if (_state.IsLayer) throw new InvalidOperationException("Restore called while a layer is open; use PopLayer.");
        if (_state.IsVisualSlot) throw new InvalidOperationException("Restore called while a visual slot is open; use PopVisualSlot.");
        _state = _stack.Pop();
        WriteEmpty(DrawOp.Restore);
    }

    public void Translate(float dx, float dy)
    {
        if (dx == 0 && dy == 0) return;
        if (!IsFinite(dx) || !IsFinite(dy)) return;
        // 与回放端相同的累加方式（MatrixExtensions.PreTranslate），录制时跟踪的变换（剔除、边界）与光栅化一致
        byte ctmKind = (byte)(_state.Flags & StateCtmMask);
        if (ctmKind <= StateCtmTranslation)
        {
            float tx = MatrixExtensions.IsNearInteger(dx, out float sx) ? _state.Ctm.M31 + sx : dx + _state.Ctm.M31;
            float ty = MatrixExtensions.IsNearInteger(dy, out float sy) ? _state.Ctm.M32 + sy : dy + _state.Ctm.M32;
            _state.Ctm.M31 = tx;
            _state.Ctm.M32 = ty;
            byte nextKind = tx == 0f && ty == 0f ? StateCtmIdentity : StateCtmTranslation;
            _state.Flags = (byte)((_state.Flags & ~StateCtmMask) | nextKind);
        }
        else
        {
            _state.Ctm = _state.Ctm.PreTranslate(dx, dy);
        }
        Write(DrawOp.Translate, DrawFlags.None, new TranslateCmd { Dx = dx, Dy = dy });
    }

    /// <summary>把 <paramref name="matrix"/> 作用于其后的绘制（先应用 matrix，再应用已有变换）。</summary>
    public void Transform(in Matrix3x2 matrix)
    {
        if (matrix.IsIdentity) return;
        if (!IsFinite(matrix)) return;
        _state.Ctm = matrix * _state.Ctm;
        _state.Flags = (byte)((_state.Flags & ~StateCtmMask) | ClassifyCtm(in _state.Ctm));
        Write(DrawOp.Transform, DrawFlags.None, new TransformCmd { Matrix = matrix });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void ClipRect(Rect rect, bool antiAlias = true)
    {
        if (!rect.IsFinite) return;
        IntersectClip(TransformBoundsFast(rect));
        Write(DrawOp.ClipRect, antiAlias ? DrawFlags.AntiAlias : DrawFlags.None, new ClipRectCmd { Rect = rect });
    }

    public void ClipRoundRect(in RoundRect shape, bool antiAlias = true)
    {
        if (!shape.Rect.IsFinite) return;
        IntersectClip(TransformBoundsFast(shape.Rect));
        Write(DrawOp.ClipRoundRect, antiAlias ? DrawFlags.AntiAlias : DrawFlags.None, new ClipRoundRectCmd { Shape = shape });
    }

    public void ClipPath(VectorPath path, bool antiAlias = true)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        IntersectClip(TransformBoundsFast(path.Bounds));
        Write(DrawOp.ClipPath, antiAlias ? DrawFlags.AntiAlias : DrawFlags.None, new ClipPathCmd { PathRef = AddResource(path) });
    }

    // ---------------------------------------------------------------- 图元

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void FillRect(Rect rect, Paint paint)
    {
        if (rect.IsEmpty || !rect.IsFinite || IsInvisible(paint)) return;
        Include(rect);
        Write(DrawOp.FillRect, Flags(paint), new FillRectCmd { Rect = rect, Paint = Encode(paint) });
    }

    /// <summary>
    /// 纯色快速路径（与 <c>FillRect(rect, (Paint)color)</c> 的编码完全一致）：不构造 <see cref="Paint"/> 与
    /// <see cref="SolidColorBrush"/>，绘制热路径上的每条纯色命令因此零分配。混合模式固定为 SrcOver、抗锯齿开启。
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void FillRect(Rect rect, Color color)
    {
        if (rect.IsEmpty || !rect.IsFinite || color.IsTransparent) return;
        Include(rect);
        Write(DrawOp.FillRect, DrawFlags.AntiAlias, new FillRectCmd { Rect = rect, Paint = new PaintData(color, -1, BlendMode.SrcOver) });
    }

    public void FillRoundRect(in RoundRect shape, Paint paint)
    {
        if (shape.Rect.IsEmpty || !shape.Rect.IsFinite || IsInvisible(paint)) return;
        if (shape.IsRect) { FillRect(shape.Rect, paint); return; }
        Include(shape.Rect);
        Write(DrawOp.FillRoundRect, Flags(paint), new FillRoundRectCmd { Shape = shape, Paint = Encode(paint) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void FillRoundRect(in RoundRect shape, Color color)
    {
        if (shape.Rect.IsEmpty || !shape.Rect.IsFinite || color.IsTransparent) return;
        if (shape.IsRect) { FillRect(shape.Rect, color); return; }
        Include(shape.Rect);
        Write(DrawOp.FillRoundRect, DrawFlags.AntiAlias, new FillRoundRectCmd { Shape = shape, Paint = new PaintData(color, -1, BlendMode.SrcOver) });
    }

    public void StrokeRect(Rect rect, Paint paint, Stroke stroke)
    {
        if (!rect.IsFinite || !IsDrawable(stroke) || IsInvisible(paint)) return;
        Include(rect.Inflate(stroke.Outset));
        Write(DrawOp.StrokeRect, Flags(paint), new StrokeRectCmd { Rect = rect, Paint = Encode(paint), StrokeRef = AddResource(stroke) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void StrokeRect(Rect rect, Color color, Stroke stroke)
    {
        if (!rect.IsFinite || !IsDrawable(stroke) || color.IsTransparent) return;
        Include(rect.Inflate(stroke.Outset));
        Write(DrawOp.StrokeRect, DrawFlags.AntiAlias, new StrokeRectCmd { Rect = rect, Paint = new PaintData(color, -1, BlendMode.SrcOver), StrokeRef = AddResource(stroke) });
    }

    public void StrokeRoundRect(in RoundRect shape, Paint paint, Stroke stroke)
    {
        if (!shape.Rect.IsFinite || !IsDrawable(stroke) || IsInvisible(paint)) return;
        Include(shape.Rect.Inflate(stroke.Outset));
        Write(DrawOp.StrokeRoundRect, Flags(paint), new StrokeRoundRectCmd { Shape = shape, Paint = Encode(paint), StrokeRef = AddResource(stroke) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void StrokeRoundRect(in RoundRect shape, Color color, Stroke stroke)
    {
        if (!shape.Rect.IsFinite || !IsDrawable(stroke) || color.IsTransparent) return;
        Include(shape.Rect.Inflate(stroke.Outset));
        Write(DrawOp.StrokeRoundRect, DrawFlags.AntiAlias, new StrokeRoundRectCmd { Shape = shape, Paint = new PaintData(color, -1, BlendMode.SrcOver), StrokeRef = AddResource(stroke) });
    }

    public void DrawLine(Point p0, Point p1, Paint paint, Stroke stroke)
    {
        if (!IsFinite(p0.X) || !IsFinite(p0.Y) || !IsFinite(p1.X) || !IsFinite(p1.Y)) return;
        if (!IsDrawable(stroke) || IsInvisible(paint)) return;
        if (p0 == p1 && stroke.Cap == StrokeCap.Butt) return;
        var r = Rect.FromLTRB(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y), Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y));
        Include(r.Inflate(stroke.Outset));
        Write(DrawOp.DrawLine, Flags(paint), new DrawLineCmd { P0 = p0, P1 = p1, Paint = Encode(paint), StrokeRef = AddResource(stroke) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void DrawLine(Point p0, Point p1, Color color, Stroke stroke)
    {
        if (!IsFinite(p0.X) || !IsFinite(p0.Y) || !IsFinite(p1.X) || !IsFinite(p1.Y)) return;
        if (!IsDrawable(stroke) || color.IsTransparent) return;
        if (p0 == p1 && stroke.Cap == StrokeCap.Butt) return;
        var r = Rect.FromLTRB(Math.Min(p0.X, p1.X), Math.Min(p0.Y, p1.Y), Math.Max(p0.X, p1.X), Math.Max(p0.Y, p1.Y));
        Include(r.Inflate(stroke.Outset));
        Write(DrawOp.DrawLine, DrawFlags.AntiAlias, new DrawLineCmd { P0 = p0, P1 = p1, Paint = new PaintData(color, -1, BlendMode.SrcOver), StrokeRef = AddResource(stroke) });
    }

    public void FillPath(VectorPath path, Paint paint) => FillPath(path, paint, EdgeCompensation.None);

    /// <summary>同 <see cref="FillPath(VectorPath, Paint)"/>，并按 <paramref name="edges"/> 调整抗锯齿边缘的覆盖度。</summary>
    public void FillPath(VectorPath path, Paint paint, EdgeCompensation edges)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (path.IsEmpty || IsInvisible(paint)) return;
        Include(path.Bounds);
        Write(DrawOp.FillPath, Flags(paint) | EdgeFlags(paint, edges), new FillPathCmd { PathRef = AddResource(path), Paint = Encode(paint) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void FillPath(VectorPath path, Color color)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (path.IsEmpty || color.IsTransparent) return;
        Include(path.Bounds);
        Write(DrawOp.FillPath, DrawFlags.AntiAlias, new FillPathCmd { PathRef = AddResource(path), Paint = new PaintData(color, -1, BlendMode.SrcOver) });
    }

    public void StrokePath(VectorPath path, Paint paint, Stroke stroke) => StrokePath(path, paint, stroke, EdgeCompensation.None);

    /// <summary>同 <see cref="StrokePath(VectorPath, Paint, Stroke)"/>，并按 <paramref name="edges"/> 调整抗锯齿边缘的覆盖度。</summary>
    public void StrokePath(VectorPath path, Paint paint, Stroke stroke, EdgeCompensation edges)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (path.IsEmpty || !IsDrawable(stroke) || IsInvisible(paint)) return;
        Include(path.Bounds.Inflate(stroke.Outset));
        Write(DrawOp.StrokePath, Flags(paint) | EdgeFlags(paint, edges),
            new StrokePathCmd { PathRef = AddResource(path), Paint = Encode(paint), StrokeRef = AddResource(stroke) });
    }

    /// <summary><see cref="EdgeCompensation.Auto"/> 在录制时按画刷颜色定下方向，回放端只看命令头里的标志位。</summary>
    static DrawFlags EdgeFlags(in Paint paint, EdgeCompensation edges)
    {
        switch (edges)
        {
            case EdgeCompensation.DarkOnLight: return DrawFlags.DarkOnLightEdges;
            case EdgeCompensation.LightOnDark: return DrawFlags.LightOnDarkEdges;
            case EdgeCompensation.Auto:
                if (!paint.TryGetSolidColor(out var c)) return DrawFlags.None;
                float luma = 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
                if (luma <= 0.40f) return DrawFlags.DarkOnLightEdges;
                return luma >= 0.75f ? DrawFlags.LightOnDarkEdges : DrawFlags.None;
            default: return DrawFlags.None;
        }
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void StrokePath(VectorPath path, Color color, Stroke stroke)
    {
        if (path is null) throw new ArgumentNullException(nameof(path));
        if (path.IsEmpty || !IsDrawable(stroke) || color.IsTransparent) return;
        Include(path.Bounds.Inflate(stroke.Outset));
        Write(DrawOp.StrokePath, DrawFlags.AntiAlias, new StrokePathCmd { PathRef = AddResource(path), Paint = new PaintData(color, -1, BlendMode.SrcOver), StrokeRef = AddResource(stroke) });
    }

    public void FillEllipse(Rect rect, Paint paint)
    {
        if (rect.IsEmpty || !rect.IsFinite || IsInvisible(paint)) return;
        Include(rect);
        Write(DrawOp.FillEllipse, Flags(paint), new FillEllipseCmd { Rect = rect, Paint = Encode(paint) });
    }

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void FillEllipse(Rect rect, Color color)
    {
        if (rect.IsEmpty || !rect.IsFinite || color.IsTransparent) return;
        Include(rect);
        Write(DrawOp.FillEllipse, DrawFlags.AntiAlias, new FillEllipseCmd
        {
            Rect = rect, Paint = new PaintData(color, -1, BlendMode.SrcOver),
        });
    }

    public void FillCircle(Point center, float radius, Paint paint) =>
        FillEllipse(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), paint);

    /// <summary>纯色快速路径，见 <see cref="FillRect(Rect, Color)"/>。</summary>
    public void FillCircle(Point center, float radius, Color color) =>
        FillEllipse(new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2), color);

    /// <summary>
    /// 绘制已整形的字形串。<paramref name="origin"/> 是字形位置的参照原点（通常为第一个字形在基线上的原点）。
    /// 字形串以引用进入资源表（不复制）；空字形串、字号为 0、原点非有限值或不可见的画刷不录制。
    /// </summary>
    public void DrawGlyphRun(GlyphRun run, Point origin, Paint paint)
    {
        if (run is null) throw new ArgumentNullException(nameof(run));
        if (paint is null) throw new ArgumentNullException(nameof(paint));
        if (run.IsEmpty || !IsFinite(origin.X) || !IsFinite(origin.Y) || IsInvisible(paint)) return;
        var bounds = run.Bounds;
        if (!bounds.IsFinite) return;
        Include(bounds.Offset(origin.X, origin.Y));
        Write(DrawOp.DrawGlyphRun, Flags(paint), new DrawGlyphRunCmd { GlyphRunRef = AddResource(run), Origin = origin, Paint = Encode(paint) });
    }

    /// <summary>
    /// 零堆分配内联录制单行水平字形串（操作码 55）：直接把 <paramref name="xs"/> 与 <paramref name="glyphs"/> 写入命令流，
    /// 资源表只共享不可变的 <see cref="FontFace"/>（消除高频动态文本的逐帧 <see cref="GlyphRun"/> / 数组分配与资源表哈希）。
    /// </summary>
    public void DrawHorizontalGlyphRun(
        FontFace face,
        float size,
        ReadOnlySpan<ushort> glyphs,
        ReadOnlySpan<float> xs,
        Rect localBounds,
        Point origin,
        Paint paint,
        GlyphRunFlags flags = GlyphRunFlags.None,
        FontVariation variation = default)
    {
        if (_finished) throw new InvalidOperationException("DrawingContext has already been finished.");
        if (face is null) throw new ArgumentNullException(nameof(face));
        if (paint is null) throw new ArgumentNullException(nameof(paint));
        int count = glyphs.Length;
        if (count == 0 || count != xs.Length || count > 2048 || !(size > 0) || float.IsInfinity(size)) return;
        if (!IsFinite(origin.X) || !IsFinite(origin.Y) || IsInvisible(paint) || !localBounds.IsFinite) return;

        Include(localBounds.Offset(origin.X, origin.Y));
        var cmd = new DrawGlyphRunInlineCmd
        {
            FaceRef = AddResource(face),
            VariationRef = variation.IsDefault ? -1 : AddResource(variation.RawSettings!),
            Size = size,
            Origin = origin,
            Paint = Encode(paint),
            GlyphCount = (ushort)count,
            RunFlags = flags,
            Reserved = 0,
        };
        int cmdBytes = Unsafe.SizeOf<DrawGlyphRunInlineCmd>();
        int xsBytes = count * sizeof(float);
        int glyphsBytes = count * sizeof(ushort);
        int rawPayload = cmdBytes + xsBytes + glyphsBytes;
        int totalSize = 4 + ((rawPayload + 3) & ~3);
        EnsureCapacity(totalSize);

        var slice = _buffer.AsSpan(_length, totalSize);
        if ((rawPayload & 3) != 0)
            slice.Slice(4 + rawPayload).Clear();
        ref byte dst = ref MemoryMarshal.GetReference(slice);
        Unsafe.WriteUnaligned(ref dst, new CommandHeader { Op = DrawOp.DrawGlyphRunInline, Flags = Flags(paint), Size4 = (ushort)(totalSize / 4) });
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, 4), cmd);
        MemoryMarshal.AsBytes(xs).CopyTo(slice.Slice(4 + cmdBytes, xsBytes));
        MemoryMarshal.AsBytes(glyphs).CopyTo(slice.Slice(4 + cmdBytes + xsBytes, glyphsBytes));
        _length += totalSize;
        _commandCount++;
    }

    /// <summary>
    /// 把位图的 <paramref name="source"/> 部分（纹素坐标，可为小数）画到 <paramref name="destination"/>（局部坐标），受当前变换、裁剪约束，
    /// 以 SrcOver 合成并乘上 <paramref name="opacity"/>（design/13，操作码 34）。
    /// <para>
    /// 与 Canvas 2D 的 <c>drawImage</c> 相同，超出位图范围的 <paramref name="source"/> 先裁到位图内，<paramref name="destination"/> 按同一比例收缩。
    /// 采样只读取源矩形覆盖到的纹素（边缘按钳制处理，不会渗入源矩形之外的像素）；目标矩形的边缘按解析覆盖率抗锯齿。
    /// 位图以引用进入资源表，像素在渲染时读取：录制之后改写像素要调用 <see cref="Bitmap.Invalidate"/>。
    /// 空或非有限的矩形、非有限或不大于 0 的不透明度、已释放或空的位图不录制；不透明度大于 1 按 1。
    /// </para>
    /// </summary>
    public void DrawImage(Bitmap image, Rect source, Rect destination, ImageSampling sampling = ImageSampling.Linear, float opacity = 1)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        if (image.IsDisposed || image.Width <= 0 || image.Height <= 0) return;
        if (!(opacity > 0) || float.IsNaN(opacity)) return;
        if (opacity > 1) opacity = 1;
        if (sampling != ImageSampling.Nearest) sampling = ImageSampling.Linear;
        if (!source.IsFinite || !destination.IsFinite || source.IsEmpty || destination.IsEmpty) return;

        // 源矩形裁到位图内，目标按同一映射收缩（用 double 计算，极端比例下也不溢出）
        var clipped = source.Intersect(new Rect(0, 0, image.Width, image.Height));
        if (clipped.IsEmpty) return;
        if (clipped != source)
        {
            double sx = destination.Width / (double)source.Width, sy = destination.Height / (double)source.Height;
            double l = destination.X + (clipped.Left - (double)source.Left) * sx;
            double t = destination.Y + (clipped.Top - (double)source.Top) * sy;
            double r = destination.X + (clipped.Right - (double)source.Left) * sx;
            double b = destination.Y + (clipped.Bottom - (double)source.Top) * sy;
            destination = Rect.FromLTRB((float)l, (float)t, (float)r, (float)b);
            source = clipped;
            if (!destination.IsFinite || destination.IsEmpty) return;
        }
        Include(destination);
        Write(DrawOp.DrawImage, DrawFlags.AntiAlias, new DrawImageCmd(AddResource(image), source, destination, sampling, opacity));
    }

    /// <summary>把整张位图画到 <paramref name="destination"/>，见 <see cref="DrawImage(Bitmap, Rect, Rect, ImageSampling, float)"/>。</summary>
    public void DrawImage(Bitmap image, Rect destination, ImageSampling sampling = ImageSampling.Linear, float opacity = 1)
    {
        if (image is null) throw new ArgumentNullException(nameof(image));
        DrawImage(image, new Rect(0, 0, image.Width, image.Height), destination, sampling, opacity);
    }

    /// <summary>
    /// 绘制零拷贝外部 GPU 表面（design/33 操作码 39）：将 <paramref name="surface"/> 最新提交的 GPU 纹理（或软件降级位图）
    /// 映射到 <paramref name="destination"/>（局部坐标），并接受当前变换、裁剪、不透明度与混合状态。
    /// </summary>
    public void DrawGpuSurface(Interop.GpuSurface surface, Rect destination, ImageSampling sampling = ImageSampling.Linear, float opacity = 1)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        if (destination.IsEmpty || !destination.IsFinite) return;
        if (!(opacity > 0)) return;
        if (opacity > 1) opacity = 1;
        Include(destination);
        Write(DrawOp.DrawGpuSurface, DrawFlags.AntiAlias,
            new DrawGpuSurfaceCmd(AddResource(surface), destination, sampling, opacity));
    }

    /// <summary>CSS box-shadow。外阴影只画在形状之外，内阴影只画在形状之内。</summary>
    public void DrawBoxShadow(in RoundRect shape, in BoxShadow shadow)
    {
        if (!shape.Rect.IsFinite || shadow.Color.IsTransparent) return;
        if (shadow.Inset)
            Include(shape.Rect);
        else
            Include(shape.Rect.Inflate(Math.Max(0, shadow.Spread) + Math.Max(0, shadow.Blur) * 1.5f + 2f).Offset(shadow.OffsetX, shadow.OffsetY));
        Write(DrawOp.DrawBoxShadow, DrawFlags.AntiAlias, new BoxShadowCmd
        {
            Shape = shape, OffsetX = shadow.OffsetX, OffsetY = shadow.OffsetY, Blur = shadow.Blur,
            Spread = shadow.Spread, Color = shadow.Color, Inset = shadow.Inset ? 1 : 0,
        });
    }

    // ---------------------------------------------------------------- 分组

    /// <summary>
    /// 开启隔离组（design/13 的 PushLayer）：组内容先画在透明表面上，再经可选的滤镜、以不透明度与混合模式合成回父表面。
    /// 有滤镜时组内容不受外层裁剪限制（只受 <see cref="LayerOptions.Bounds"/> 限制），滤镜的结果再受外层裁剪。
    /// </summary>
    public void PushLayer(in LayerOptions options)
    {
        _stack.Push(_state);
        byte ctmKind = (byte)(_state.Flags & StateCtmMask);
        var filter = options.Filter;
        Rect? bounds = options.Bounds is { } ob && ob.IsFinite ? ob : null;
        if (filter is not null)
        {
            // 组内容的包围盒单独累计：外层裁剪不限制滤镜的输入
            var clip = bounds is { } b ? TransformBoundsFast(b) : (Rect?)null;
            (_layerStates ??= new Stack<LayerState>()).Push(new LayerState(filter, _bounds, _state.Clip, null));
            _state = new State(_state.Ctm, clip, (byte)(StateFlagLayer | StateFlagHasLayerState | ctmKind));
            _bounds = Rect.Empty;
        }
        else
        {
            var clip = _state.Clip;
            if (bounds is { } b)
            {
                var dev = TransformBoundsFast(b);
                clip = clip is { } c ? IntersectConservative(c, dev) : dev;
            }
            _state = new State(_state.Ctm, clip, (byte)(StateFlagLayer | ctmKind));
        }
        Write(DrawOp.PushLayer, DrawFlags.None, new PushLayerCmd
        {
            Bounds = bounds ?? Rect.Empty,
            HasBounds = bounds.HasValue ? (byte)1 : (byte)0,
            Opacity = Clamp01(options.Opacity),
            BlendMode = options.BlendMode,
            HasFilter = filter is null ? (byte)0 : (byte)1,
            FilterRef = filter is null ? -1 : AddResource(filter),
        });
    }

    /// <summary>
    /// 开启带 4×4 透视投影的隔离图层（design/33 操作码 52）：组内容按局部坐标绘制到离屏平面，
    /// <see cref="PopLayer"/> 时经 <paramref name="transform"/> 投影到父坐标空间并以不透明度与混合模式合成。
    /// </summary>
    public void PushPerspectiveLayer(in Matrix4x4 transform, in LayerOptions options, bool backfaceHidden = false)
    {
        _stack.Push(_state);
        Rect? bounds = options.Bounds is { } ob && ob.IsFinite ? ob : null;
        // 组内容在局部 2D 坐标中独立累计包围盒，PopLayer 时再经 4×4 投影并入外层包围盒
        (_layerStates ??= new Stack<LayerState>()).Push(new LayerState(null, _bounds, _state.Clip, transform));
        _state = new State(Matrix3x2.Identity, bounds, StateFlagLayer | StateFlagHasLayerState);
        _bounds = Rect.Empty;
        Write(DrawOp.PushPerspectiveLayer, DrawFlags.AntiAlias, new PushPerspectiveLayerCmd
        {
            Transform = transform,
            Bounds = bounds ?? Rect.Empty,
            HasBounds = bounds.HasValue ? (byte)1 : (byte)0,
            Opacity = Clamp01(options.Opacity),
            BlendMode = options.BlendMode,
            BackfaceHidden = backfaceHidden ? (byte)1 : (byte)0,
        });
    }

    public void PopLayer()
    {
        if (!_state.IsLayer) throw new InvalidOperationException("PopLayer without matching PushLayer.");
        var inner = _state;
        _state = _stack.Pop();
        if (inner.HasLayerState)
        {
            var ls = _layerStates!.Pop();
            if (ls.Perspective is { } m4)
            {
                var content = _bounds;
                var merged = ls.OuterBounds;
                if (content.Width > 0 || content.Height > 0)
                {
                    var proj = ProjectBounds4x4(content, in m4, _state.Ctm);
                    if (ls.OuterClip is { } oc) proj = IntersectConservative(oc, proj);
                    if (proj.IsFinite && !proj.IsEmpty) merged = merged.Union(proj);
                }
                _bounds = merged;
            }
            else if (ls.Filter is { } filter)
            {
                // 组内容（设备坐标）按滤镜外扩（局部外扩量按当前变换的最大缩放换算），再受外层裁剪
                var content = _bounds;
                var merged = ls.OuterBounds;
                if (content.Width > 0 || content.Height > 0)
                {
                    filter.GetOutset(out float l, out float t, out float r, out float b);
                    float k = inner.Ctm.MaxScale();
                    var dev = Rect.FromLTRB(content.Left - l * k, content.Top - t * k, content.Right + r * k, content.Bottom + b * k);
                    if (ls.OuterClip is { } oc) dev = IntersectConservative(oc, dev);
                    if (dev.IsFinite) merged = merged.Union(dev);
                }
                _bounds = merged;
            }
        }
        WriteEmpty(DrawOp.PopLayer);
    }

    /// <summary>
    /// 压入间接合成槽（design/39 D82，操作码 53）：渲染后端按 <paramref name="slotId"/> 与 <paramref name="generation"/>
    /// 从 <see cref="VisualSlotTable"/> O(1) 读取本帧最新变换、透明度与可选裁剪，允许零重录动画帧复用同一份 <see cref="DisplayList"/>。
    /// 必须与 <see cref="PopVisualSlot"/> 配对。
    /// </summary>
    public void PushVisualSlot(uint slotId, uint generation, Rect localBounds, bool canNeedLayer = true)
    {
        _stack.Push(_state);
        _state = new State(_state.Ctm, _state.Clip, (byte)(StateFlagVisualSlot | (_state.Flags & StateCtmMask)));
        _hasVisualSlot = true;
        Write(DrawOp.PushVisualSlot, DrawFlags.None, new PushVisualSlotCmd
        {
            SlotId = slotId,
            Generation = generation,
            LocalBounds = localBounds,
            Flags = canNeedLayer ? (byte)1 : (byte)0,
        });
    }

    /// <summary>弹出与最近一次 <see cref="PushVisualSlot"/> 配对的间接合成槽（操作码 54）。</summary>
    public void PopVisualSlot()
    {
        if (_stack.Count == 0 || !_state.IsVisualSlot)
            throw new InvalidOperationException("PopVisualSlot without matching PushVisualSlot.");
        _state = _stack.Pop();
        WriteEmpty(DrawOp.PopVisualSlot);
    }

    /// <summary>
    /// 录制间接动态文本字形槽（操作码 56）：渲染后端按 <paramref name="slotId"/> 与 <paramref name="generation"/>
    /// 从 <see cref="VisualSlotTable"/> 读取本帧最新的字形 ID、水平偏移与颜色。
    /// </summary>
    public void DrawLiveTextSlot(uint slotId, uint generation, Rect bounds, bool antiAlias = true)
    {
        _hasVisualSlot = true;
        if (bounds.IsFinite && !bounds.IsEmpty) Include(bounds);
        Write(DrawOp.DrawLiveTextSlot, antiAlias ? DrawFlags.AntiAlias : DrawFlags.None, new DrawLiveTextSlotCmd
        {
            SlotId = slotId,
            Generation = generation,
        });
    }

    static Rect ProjectBounds4x4(Rect r, in Matrix4x4 m4, in Matrix3x2 ctm)
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool any = false;
        ProjectCorner(r.Left, r.Top, in m4, in ctm, ref minX, ref minY, ref maxX, ref maxY, ref any);
        ProjectCorner(r.Right, r.Top, in m4, in ctm, ref minX, ref minY, ref maxX, ref maxY, ref any);
        ProjectCorner(r.Right, r.Bottom, in m4, in ctm, ref minX, ref minY, ref maxX, ref maxY, ref any);
        ProjectCorner(r.Left, r.Bottom, in m4, in ctm, ref minX, ref minY, ref maxX, ref maxY, ref any);
        return any ? Rect.FromLTRB(minX, minY, maxX, maxY) : Rect.Empty;
    }

    static void ProjectCorner(float x, float y, in Matrix4x4 m, in Matrix3x2 ctm,
        ref float minX, ref float minY, ref float maxX, ref float maxY, ref bool any)
    {
        float px = x * m.M11 + y * m.M21 + m.M41;
        float py = x * m.M12 + y * m.M22 + m.M42;
        float pw = x * m.M14 + y * m.M24 + m.M44;
        if (pw <= 1e-4f) pw = 1e-4f;
        float lx = px / pw, ly = py / pw;
        float dx = lx * ctm.M11 + ly * ctm.M21 + ctm.M31;
        float dy = lx * ctm.M12 + ly * ctm.M22 + ctm.M32;
        if (!float.IsFinite(dx) || !float.IsFinite(dy)) return;
        any = true;
        if (dx < minX) minX = dx;
        if (dy < minY) minY = dy;
        if (dx > maxX) maxX = dx;
        if (dy > maxY) maxY = dy;
    }

    /// <summary>
    /// 背景滤镜（CSS <c>backdrop-filter</c>，design/13 操作码 38）：当前表面上已经画好的内容在 <paramref name="shape"/> 之内
    /// 被替换为经 <paramref name="filter"/> 处理后的结果，按形状的覆盖率 × <paramref name="opacity"/> 与原内容插值。
    /// 「当前表面」是最内层的离屏图层（不需要离屏的组不算），没有时是渲染目标——即 CSS 的 backdrop root。
    /// 滤镜读取形状设备包围盒外扩滤镜范围之内的背景（不受裁剪限制），所以局部重绘时调用方要保证这个范围在重绘区域之内。
    /// 空滤镜、空形状、不大于 0 或 NaN 的不透明度不录制；不透明度大于 1 按 1。
    /// </summary>
    public void DrawBackdrop(in RoundRect shape, Filter filter, float opacity = 1)
    {
        if (filter is null) throw new ArgumentNullException(nameof(filter));
        if (filter.IsEmpty || shape.Rect.IsEmpty || !shape.Rect.IsFinite) return;
        if (!(opacity > 0)) return;
        if (opacity > 1) opacity = 1;
        Include(shape.Rect);
        _hasBackdrop = true;
        _backdropCount++;
        Write(DrawOp.DrawBackdrop, DrawFlags.AntiAlias, new DrawBackdropCmd { Shape = shape, FilterRef = AddResource(filter), Opacity = opacity });
    }

    /// <summary>嵌入一个子 DisplayList（引用，不拷贝），在当前变换与裁剪下重放。</summary>
    public void DrawDisplayList(DisplayList child)
    {
        if (child is null) throw new ArgumentNullException(nameof(child));
        if (child.IsEmpty) return;
        Include(child.Bounds);
        _hasBackdrop |= child.HasBackdrop;
        _hasVisualSlot |= child.HasVisualSlot;
        Write(DrawOp.DrawDisplayList, DrawFlags.None, new DrawDisplayListCmd { DisplayListRef = AddResource(child.SnapshotCommands()) });
    }

    /// <summary>不产生像素：把其后的命令归属到某个元素，供 DevTools 与命中测试使用。</summary>
    public void Annotate(long elementId, int category = 0) =>
        Write(DrawOp.Annotation, DrawFlags.None, new AnnotationCmd { ElementId = elementId, Category = category });

    // ---------------------------------------------------------------- 完成

    /// <summary>冻结并返回 DisplayList。未配对的 Save / PushLayer 会被自动关闭。</summary>
    public DisplayList Finish() => FinishKeepingBuffer(0);

    /// <summary>
    /// 复用调用方拥有的双缓冲字节数组冻结 <see cref="DisplayList"/>，彻底消除整帧大命令流（&gt; 85 KB）的逐帧 LOH 分配与清零开销。
    /// 调用方须保证在下一轮复用同一 <paramref name="reusableBytes"/> 之前不再有渲染线程读取上一次产出的列表。
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public DisplayList FinishReusing(ref byte[]? reusableBytes) => FinishReusing(ref reusableBytes, null);

    /// <summary>双缓冲帧管线的独占存储；返回的列表和命令仅在再次使用同一缓冲区之前有效。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public struct FrameBuffer
    {
        internal byte[]? Bytes;
        internal DisplayList? List;
    }

    /// <summary>
    /// 将帧存储移入录制器，直接写入最终缓冲区。开始执行时上一次借用的列表即失效；
    /// 调用方必须确保读者已退出，且不得复制帧槽。配合 FinishReusing(ref frame) 使用。
    /// </summary>
    public void ResetForFrame(ref FrameBuffer frame, int initialCapacity = 4096)
    {
        Reset(0);
        _storage = Storage.Frame;
        _buffer = frame.Bytes ?? GC.AllocateUninitializedArray<byte>(Math.Max(initialCapacity, 64));
        _frameShell = frame.List;
        frame = default;
    }

    /// <summary>为跨帧保留的列表独占分配存储。按上一次的命令字节数预估，提交时转移所有权。</summary>
    public void ResetForRetained(int expectedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedBytes);
        Reset(0);
        _storage = Storage.Retained;
        _buffer = GC.AllocateUninitializedArray<byte>(Math.Max(expectedBytes, 64));
    }

    /// <summary>复用帧命令存储。需要跨帧保留命令的调用方应使用 Finish。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public DisplayList FinishReusing(ref FrameBuffer frame)
    {
        var result = FinishReusing(ref frame.Bytes, frame.List);
        frame.List = result.IsEmpty ? null : result;
        return result;
    }

    // 快速滚动时可见行数来回变化。按精确长度保留至多一份小表，不持有帧资源。
    // 只收回上一轮借用期已经结束、且从未与快照或外部读者共享的数组。
    internal object[] CopyFrameResources(object[]? released)
    {
        const int maxCount = 32;
        if (released is { Length: > 0 and <= maxCount })
        {
            _spareFrameTables ??= new object[maxCount + 1][];
            Array.Clear(released, 0, released.Length);
            _spareFrameTables[released.Length] = released;
        }
        int count = _resources.Count;
        if (count > maxCount || _spareFrameTables?[count] is not { } table) return _resources.ToArray();
        _spareFrameTables[count] = null;
        _resources.CopyTo(table);
        return table;
    }

    DisplayList FinishReusing(ref byte[]? reusableBytes, DisplayList? previous)
    {
        EndRecording();
        if (_commandCount == 0)
        {
            if (_storage == Storage.Frame) reusableBytes = _buffer;
            ReturnBuffer();
            return DisplayList.Empty;
        }
        if (_storage == Storage.Frame)
        {
            reusableBytes = _buffer;
            previous = _frameShell;
        }
        else
        {
            if (reusableBytes is null || reusableBytes.Length < _length)
            {
                int cap = Math.Max(_length, 4096);
                if (reusableBytes is not null) cap = Math.Max(cap, reusableBytes.Length * 2);
                reusableBytes = GC.AllocateUninitializedArray<byte>(cap);
            }
            Buffer.BlockCopy(_buffer, 0, reusableBytes, 0, _length);
        }
        var list = !_hasBitmap && previous is not null && previous.RefreshBorrowed(reusableBytes, _length, _bounds, _commandCount, _hasBackdrop, _hasVisualSlot, _resources, this)
            ? previous : new DisplayList(reusableBytes, _length, _resources.ToArray(), _bounds, _commandCount, _hasBackdrop, borrowedCommands: true, hasVisualSlot: _hasVisualSlot, hasBitmap: _hasBitmap);
        ReturnBuffer();
        return list;
    }

    void EndRecording()
    {
        if (_finished) throw new InvalidOperationException("DrawingContext has already been finished.");
        while (_stack.Count > 0)
        {
            if (_state.IsLayer) PopLayer();
            else if (_state.IsVisualSlot) PopVisualSlot();
            else Restore();
        }
        _finished = true;
    }

    /// <summary>
    /// 冻结 <see cref="DisplayList"/> 并保留小型内部字节缓冲（&lt;= <paramref name="maxRetainBytes"/>），
    /// 供对象池复用时跳过每单元一次的 <see cref="ArrayPool{T}.Rent"/> / <see cref="ArrayPool{T}.Return"/>。
    /// </summary>
    public DisplayList FinishKeepingBuffer(int maxRetainBytes = 4096)
    {
        EndRecording();
        var result = DisplayList.Empty;
        if (_commandCount != 0)
        {
            // 只有独占存储可移交。帧和池缓冲都必须快照；突发缩容时不要长期持有大数组。
            var bytes = _storage == Storage.Retained && _length >= _buffer.Length / 2
                ? _buffer : _buffer.AsSpan(0, _length).ToArray();
            result = new DisplayList(bytes, _length, _resources.ToArray(), _bounds, _commandCount, _hasBackdrop, hasVisualSlot: _hasVisualSlot, hasBitmap: _hasBitmap);
        }
        if (_storage != Storage.Pooled || _buffer.Length > maxRetainBytes) ReturnBuffer();
        return result;
    }

    public void Dispose() => ReturnBuffer();

    /// <summary>
    /// 重置录制状态但尽量保留已有小型字节缓冲（&lt;= <paramref name="maxRetainBytes"/>），供池化归还时使用。
    /// </summary>
    public void ResetForPool(int maxRetainBytes = 4096)
    {
        _stack.Clear();
        _layerStates?.Clear();
        _state = new State(Matrix3x2.Identity, null, 0);
        _bounds = Rect.Empty;
        _hasBackdrop = false;
        _hasVisualSlot = false;
        _hasBitmap = false;
        _backdropCount = 0;
        _length = 0;
        _commandCount = 0;
        _resources.Clear();
        _resourceIndex?.Clear();
        _finished = false;
        if (_storage != Storage.Pooled || _buffer.Length > maxRetainBytes) ReturnBuffer();
    }

    /// <summary>
    /// 清空录制状态并保留已分配的内部缓冲（Resources 列表、引用索引与状态栈），让同一个实例可以继续录制下一段内容。
    /// 对象池据此避免稳态帧反复分配它们的后备存储。<see cref="Finish"/> 已经把命令字节与资源复制进
    /// <see cref="DisplayList"/>，所以重置不会影响任何已产出的列表。可以在 <see cref="Finish"/> 之后或录制中途调用。
    /// </summary>
    public void Reset(int initialCapacity = 256)
    {
        if (_storage != Storage.Pooled) ReturnBuffer();
        _stack.Clear();
        _layerStates?.Clear();
        _state = new State(Matrix3x2.Identity, null, 0);
        _bounds = Rect.Empty;
        _hasBackdrop = false;
        _hasVisualSlot = false;
        _hasBitmap = false;
        _backdropCount = 0;
        _length = 0;
        _commandCount = 0;
        _resources.Clear();
        _resourceIndex?.Clear();
        _finished = false;
        if (initialCapacity <= 0)
        {
            ReturnBuffer();
        }
        else if (_buffer.Length == 0)
        {
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(64, initialCapacity));
        }
        else if (_buffer.Length < initialCapacity)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = ArrayPool<byte>.Shared.Rent(initialCapacity);
        }
    }

    void ReturnBuffer()
    {
        if (_storage == Storage.Pooled && _buffer.Length != 0) ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = Array.Empty<byte>();
        _storage = Storage.Pooled;
        _frameShell = null;
    }

    // ---------------------------------------------------------------- 内部

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static byte ClassifyCtm(in Matrix3x2 m)
    {
        if (m.M12 != 0f || m.M21 != 0f) return StateCtmGeneral;
        if (m.M11 == 1f && m.M22 == 1f)
            return m.M31 == 0f && m.M32 == 0f ? StateCtmIdentity : StateCtmTranslation;
        return StateCtmScaleTranslate;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Rect TransformBoundsFast(Rect local)
    {
        byte kind = (byte)(_state.Flags & StateCtmMask);
        if (kind == StateCtmIdentity) return local;
        if (kind == StateCtmTranslation && local.Width >= 0f && local.Height >= 0f
            && float.IsFinite(local.Right) && float.IsFinite(local.Bottom))
        {
            float tx = _state.Ctm.M31, ty = _state.Ctm.M32;
            return Rect.FromLTRB(local.X + tx, local.Y + ty, local.Right + tx, local.Bottom + ty);
        }
        return local.TransformBounds(_state.Ctm);
    }

    void IntersectClip(Rect deviceRect) =>
        _state.Clip = _state.Clip is { } c ? IntersectConservative(c, deviceRect) : deviceRect;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Include(Rect local)
    {
        var dev = TransformBoundsFast(local);
        if (_state.Clip is { } c) dev = IntersectConservative(c, dev);
        _bounds = _bounds.Union(dev);
    }

    /// <summary>
    /// 尺度无关的保守裁剪交集：当 <paramref name="clip"/> 与 <paramref name="rect"/> 严格重叠时返回精确交集；
    /// 当两者不相交或仅边界相接时，在任意缩放（含 <c>scale &lt; 1</c>）、亚像素平移或抗锯齿/取整下，
    /// 像素级共同覆盖只可能落在 <paramref name="clip"/> 最靠近 <paramref name="rect"/> 的边界处。
    /// 因此保留贴近该边界、严格位于 <paramref name="clip"/> 内部的一条非空细带，避免包围盒坍缩为 <see cref="Rect.Empty"/>。
    /// </summary>
    static Rect IntersectConservative(Rect clip, Rect rect)
    {
        if (!clip.IsFinite) return clip;
        if (clip.IsEmpty) return Rect.Empty;
        if (!rect.IsFinite) return rect;
        if (rect.IsEmpty) return Rect.Empty;

        IntersectAxis(clip.Left, clip.Right, rect.Left, rect.Right, out float l, out float r);
        IntersectAxis(clip.Top, clip.Bottom, rect.Top, rect.Bottom, out float t, out float b);
        return Rect.FromLTRB(l, t, r, b);
    }

    static void IntersectAxis(float c0, float c1, float r0, float r1, out float lo, out float hi)
    {
        float l = MathF.Max(c0, r0);
        float r = MathF.Min(c1, r1);
        if (l < r)
        {
            lo = l;
            hi = r;
            return;
        }
        const float EdgeStrip = 0.25f;
        if (c1 <= r0)
        {
            lo = MathF.Max(c0, MathF.Min(c1 - EdgeStrip, MathF.BitDecrement(c1)));
            hi = c1;
        }
        else
        {
            lo = c0;
            hi = MathF.Min(c1, MathF.Max(c0 + EdgeStrip, MathF.BitIncrement(c0)));
        }
    }

    bool _hasBitmap;

    int AddResource(object resource)
    {
        if (resource is Bitmap) _hasBitmap = true;
        int count = _resources.Count;
        if (count <= 4)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(_resources[i], resource)) return i;
            }
            _resources.Add(resource);
            return count;
        }
        // 小列表不建索引。首次晋升时预留已有资源和新资源的空间，池化时复用。
        var index = _resourceIndex ??= [with(capacity: count + 1, comparer: ReferenceEqualityComparer.Instance)];
        if (index.Count == 0)
        {
            for (int i = 0; i < count; i++)
                index.Add(_resources[i], i);
        }
        ref int slot = ref CollectionsMarshal.GetValueRefOrAddDefault(index, resource, out bool exists);
        if (exists) return slot;
        slot = count;
        _resources.Add(resource);
        return count;
    }

    PaintData Encode(in Paint paint) =>
        paint.TryGetSolidColor(out var color)
            ? new PaintData(color, -1, paint.BlendMode)
            : new PaintData(default, AddResource(paint.Brush), paint.BlendMode);

    static DrawFlags Flags(in Paint paint) => paint.AntiAlias ? DrawFlags.AntiAlias : DrawFlags.None;

    static bool IsInvisible(in Paint paint) =>
        !paint.HasValue || (paint.TryGetSolidColor(out var color) && color.IsTransparent && paint.BlendMode == BlendMode.SrcOver);

    static bool IsDrawable(Stroke stroke) => stroke is not null && stroke.Width > 0 && IsFinite(stroke.Width);

    static bool IsFinite(float v) => float.IsFinite(v);

    static bool IsFinite(in Matrix3x2 m) =>
        IsFinite(m.M11) && IsFinite(m.M12) && IsFinite(m.M21) && IsFinite(m.M22) && IsFinite(m.M31) && IsFinite(m.M32);

    static float Clamp01(float v) => v < 0 ? 0 : v > 1 ? 1 : v;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void WriteEmpty(DrawOp op)
    {
        EnsureCapacity(4);
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _length),
            new CommandHeader { Op = op, Flags = DrawFlags.None, Size4 = 1 });
        _length += 4;
        _commandCount++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void Write<T>(DrawOp op, DrawFlags flags, in T payload) where T : unmanaged
    {
        if (_finished) ThrowFinished();
        int rawSize = Unsafe.SizeOf<T>();
        int size = 4 + ((rawSize + 3) & ~3);
        EnsureCapacity(size);
        ref byte dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _length);
        if ((rawSize & 3) != 0)
            MemoryMarshal.CreateSpan(ref Unsafe.Add(ref dst, 4 + rawSize), size - 4 - rawSize).Clear();
        Unsafe.WriteUnaligned(ref dst, new CommandHeader { Op = op, Flags = flags, Size4 = (ushort)(size / 4) });
        Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, 4), payload);
        _length += size;
        _commandCount++;
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn, MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowFinished() => throw new InvalidOperationException("DrawingContext has already been finished.");

    void EnsureCapacity(int extra)
    {
        if (extra > _buffer.Length - _length) GrowBuffer(extra);
    }

    void GrowBuffer(int extra)
    {
        int capacity = Math.Max(_buffer.Length * 2, checked(_length + extra));
        var next = _storage == Storage.Pooled ? ArrayPool<byte>.Shared.Rent(capacity)
            : GC.AllocateUninitializedArray<byte>(capacity);
        Buffer.BlockCopy(_buffer, 0, next, 0, _length);
        if (_storage == Storage.Pooled && _buffer.Length > 0) ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = next;
    }
}
