using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

/// <summary>
/// DisplayList 的顺序读取器。后端解释器的典型用法：
/// <code>
/// var r = list.GetReader();
/// while (r.MoveNext()) switch (r.Op) { case DrawOp.FillRect: var c = r.Read&lt;FillRectCmd&gt;(); ... }
/// </code>
/// </summary>
public ref struct DisplayListReader
{
    readonly ReadOnlySpan<byte> _data;
    readonly object[] _resources;
    int _pos;
    int _payloadStart;
    int _payloadLength;

    internal DisplayListReader(ReadOnlySpan<byte> data, object[] resources)
    {
        _data = data;
        _resources = resources;
        _pos = 0;
        _payloadStart = 0;
        _payloadLength = 0;
        Op = DrawOp.None;
        Flags = DrawFlags.None;
        Index = -1;
    }

    public DrawOp Op { get; private set; }
    public DrawFlags Flags { get; private set; }

    /// <summary>当前命令的序号（从 0 开始）。</summary>
    public int Index { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool MoveNext()
    {
        int pos = _pos;
        int len = _data.Length;
        if ((uint)(len - pos) < 4u) return false;
        var h = Unsafe.ReadUnaligned<CommandHeader>(ref Unsafe.Add(ref MemoryMarshal.GetReference(_data), pos));
        int size = h.Size4 * 4;
        if (size < 4 || size > len - pos)
            ThrowCorrupt(pos);
        Op = h.Op;
        Flags = h.Flags;
        _payloadStart = pos + 4;
        _payloadLength = size - 4;
        _pos = pos + size;
        Index++;
        return true;
    }

    public ReadOnlySpan<byte> Payload => _data.Slice(_payloadStart, _payloadLength);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public T Read<T>() where T : unmanaged
    {
        if (Unsafe.SizeOf<T>() > _payloadLength)
            ThrowPayloadTooShort(Op, _payloadLength, typeof(T).Name, Unsafe.SizeOf<T>());
        return Unsafe.ReadUnaligned<T>(ref Unsafe.Add(ref MemoryMarshal.GetReference(_data), _payloadStart));
    }

    [DoesNotReturn, MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowCorrupt(int pos) =>
        throw new InvalidOperationException($"Corrupt display list at offset {pos}.");

    [DoesNotReturn, MethodImpl(MethodImplOptions.NoInlining)]
    static void ThrowPayloadTooShort(DrawOp op, int actual, string typeName, int needed) =>
        throw new InvalidOperationException($"Payload of {op} is {actual} bytes, {typeName} needs {needed}.");

    /// <summary>当前批量命令的内联数据，生命周期与命令缓冲一致。</summary>
    public ReadOnlySpan<Rect> GetRects() => Op is DrawOp.FillRects or DrawOp.FillRoundRects
        ? InlineItems<FillBatchCmd, Rect>() : throw new InvalidOperationException();

    public ReadOnlySpan<Point> GetPoints() => Op switch
    {
        DrawOp.FillCircles or DrawOp.FillCircleUnion => InlineItems<FillBatchCmd, Point>(),
        DrawOp.DrawPolyline => InlineItems<DrawPolylineCmd, Point>(),
        DrawOp.DrawCurve => InlineItems<DrawCurveCmd, Point>(),
        _ => throw new InvalidOperationException(),
    };

    public ReadOnlySpan<CircleInstance> GetCircleInstances() => Op == DrawOp.FillCircleInstances
        ? InlineItems<PaintData, CircleInstance>() : throw new InvalidOperationException();

    public ReadOnlySpan<LineSegment> GetLines() => Op == DrawOp.DrawLines
        ? InlineItems<DrawPolylineCmd, LineSegment>() : throw new InvalidOperationException();

    ReadOnlySpan<T> InlineItems<THeader, T>() where THeader : unmanaged where T : unmanaged
    {
        var bytes = Payload.Slice(System.Runtime.CompilerServices.Unsafe.SizeOf<THeader>());
        if (bytes.IsEmpty || bytes.Length % System.Runtime.CompilerServices.Unsafe.SizeOf<T>() != 0)
            throw new InvalidOperationException("Invalid inline primitive payload.");
        return MemoryMarshal.Cast<byte, T>(bytes);
    }

    public T GetResource<T>(int index) where T : class =>
        (T)_resources[index];

    /// <summary>读取 <see cref="DrawOp.DrawGlyphRun"/> 命令引用的字形串。</summary>
    public Text.GlyphRun GetGlyphRun(in DrawGlyphRunCmd command) => (Text.GlyphRun)_resources[command.GlyphRunRef];

    /// <summary>读取 <see cref="DrawOp.DrawGlyphRunInline"/> 命令引用的字型与紧随命令体后的内联 X 偏移/字形 ID 切片（零分配）。</summary>
    public Text.FontFace GetInlineGlyphRun(in DrawGlyphRunInlineCmd command, out ReadOnlySpan<float> xs, out ReadOnlySpan<ushort> glyphs)
        => GetInlineGlyphRun(in command, out xs, out glyphs, out _);

    /// <summary>读取 <see cref="DrawOp.DrawGlyphRunInline"/> 命令引用的字型、可变字体轴与紧随命令体后的内联 X 偏移/字形 ID 切片（零分配）。</summary>
    public Text.FontFace GetInlineGlyphRun(in DrawGlyphRunInlineCmd command, out ReadOnlySpan<float> xs, out ReadOnlySpan<ushort> glyphs, out Text.FontVariation variation)
    {
        int count = command.GlyphCount;
        int headerBytes = System.Runtime.CompilerServices.Unsafe.SizeOf<DrawGlyphRunInlineCmd>();
        int xsBytes = count * sizeof(float);
        int glyphsBytes = count * sizeof(ushort);
        if (headerBytes + xsBytes + glyphsBytes > _payloadLength)
            throw new InvalidOperationException($"Payload of {Op} is {_payloadLength} bytes, needs {headerBytes + xsBytes + glyphsBytes}.");
        var payload = _data.Slice(_payloadStart, _payloadLength);
        xs = MemoryMarshal.Cast<byte, float>(payload.Slice(headerBytes, xsBytes));
        glyphs = MemoryMarshal.Cast<byte, ushort>(payload.Slice(headerBytes + xsBytes, glyphsBytes));
        variation = command.VariationRef >= 0
            ? Text.FontVariation.FromRaw((Text.VariationSetting[])_resources[command.VariationRef])
            : default;
        return (Text.FontFace)_resources[command.FaceRef];
    }

    /// <summary>读取 <see cref="DrawOp.DrawImage"/> 命令引用的位图。</summary>
    public Bitmap GetImage(in DrawImageCmd command) => (Bitmap)_resources[command.ImageRef];

    /// <summary>读取 <see cref="DrawOp.DrawGpuSurface"/> 命令引用的外部 GPU 表面。</summary>
    public Interop.GpuSurface GetGpuSurface(in DrawGpuSurfaceCmd command) => (Interop.GpuSurface)_resources[command.SurfaceRef];

    /// <summary>读取 <see cref="DrawOp.DrawVertices"/> 命令引用的三角形网格。</summary>
    public VertexMesh GetVertexMesh(in DrawVerticesCmd command) => (VertexMesh)_resources[command.MeshRef];

    /// <summary>读取 <see cref="DrawOp.DrawVertices"/> 命令引用的可选纹理位图（无纹理时返回 null）。</summary>
    public Bitmap? GetVerticesImage(in DrawVerticesCmd command) => command.ImageRef >= 0 ? (Bitmap)_resources[command.ImageRef] : null;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public object? GetBrush(in PaintData paint) => paint.BrushRef >= 0 ? _resources[paint.BrushRef] : null;

    /// <summary>
    /// 零分支窥探下一条命令：仅当下一条是无画刷引用的纯色 <see cref="DrawOp.FillRect"/> 时推进游标并返回 true，
    /// 供 GPU 录制器批量吞吐连续矩形（如代码编辑器 Minimap 数千语法色块）。
    /// </summary>
    public bool TryMoveNextSolidFillRect(out FillRectCmd command, out bool aa)
    {
        if (_pos + 4 <= _data.Length)
        {
            var h = MemoryMarshal.Read<CommandHeader>(_data.Slice(_pos));
            if (h.Op == DrawOp.FillRect)
            {
                int size = h.Size4 * 4;
                if (size >= 4 + System.Runtime.CompilerServices.Unsafe.SizeOf<FillRectCmd>() && _pos + size <= _data.Length)
                {
                    var cmd = MemoryMarshal.Read<FillRectCmd>(_data.Slice(_pos + 4, size - 4));
                    if (cmd.Paint.BrushRef < 0 && cmd.Paint.BlendMode == BlendMode.SrcOver)
                    {
                        Op = DrawOp.FillRect;
                        Flags = h.Flags;
                        _payloadStart = _pos + 4;
                        _payloadLength = size - 4;
                        _pos += size;
                        Index++;
                        command = cmd;
                        aa = (h.Flags & DrawFlags.AntiAlias) != 0;
                        return true;
                    }
                }
            }
        }
        command = default;
        aa = false;
        return false;
    }
}
