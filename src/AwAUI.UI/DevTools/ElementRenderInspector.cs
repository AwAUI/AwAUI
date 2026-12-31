using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Imaging;

namespace AwAUI.UI;

/// <summary>
/// DevTools <c>Render</c> 域的数据源（design/20 <c>Render / Perf</c>）：把 <see cref="RenderPipeline"/> 最近一帧的
/// <see cref="DisplayList"/> 导出为层树、命令列表与二进制命令流，用渲染后端把 DisplayList 光栅化为 PNG 截图 / 回放。
/// </summary>
/// <remarks>
/// <para>当前帧管线不维护层树：<see cref="GetLayerTree"/> 如实返回单个 <c>root</c> 层，在 <see cref="RenderLayerInfo.Note"/>
/// 中说明，不伪造子层。<see cref="RenderStatsInfo.TextureBytes"/> / <see cref="RenderStatsInfo.AtlasPages"/> /
/// <see cref="RenderStatsInfo.Batches"/> 从 <see cref="RenderBackend"/> 拿不到，保持 null。</para>
/// <para>命令归属依赖 <c>Annotation</c> 命令；当前绘制管线不产生注解，因此按 <c>nodeId</c> 过滤时结果为空。</para>
/// <para>只在 UI 线程上使用。</para>
/// </remarks>
internal sealed class ElementRenderInspector : RenderInspector, IDisposable
{
    const int MaxDegradations = 64;

    readonly ElementInspectableTree _tree;
    readonly RenderPipeline _pipeline;
    readonly RenderBackend _backend;
    readonly Func<Color>? _getClearColor;
    readonly List<string> _degradations = new();
    bool _disposed;

    public ElementRenderInspector(ElementInspectableTree tree, RenderPipeline pipeline, RenderBackend backend, Func<Color>? getClearColor = null)
    {
        _tree = tree ?? throw new ArgumentNullException(nameof(tree));
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _getClearColor = getClearColor;
        _backend.Degraded += OnDegraded;
    }

    void OnDegraded(string message)
    {
        lock (_degradations)
        {
            _degradations.Add(message ?? string.Empty);
            if (_degradations.Count > MaxDegradations) _degradations.RemoveAt(0);
        }
    }

    public override RenderLayerInfo? GetLayerTree()
    {
        // 还没有出过帧：没有可检查的帧，如实返回 null（协议层据此返回 null 根）。
        if (_pipeline.FrameVersion == 0)
            return null;

        var frame = _pipeline.Frame;
        return new RenderLayerInfo("root", "root")
        {
            Bounds = frame.Bounds,
            // 帧管线不维护层树，也不报告纹理内存：MemoryBytes 保持 null（不可得），
            // 不把 DisplayList 命令流的字节数当作纹理内存上报（命令流由 Resources.getMemory 报告）。
            MemoryBytes = null,
            RepaintedFrame = _pipeline.FrameVersion,
            Note = "The frame pipeline composites a single DisplayList; it does not maintain a layer tree.",
        };
    }

    public override RenderDisplayListInfo? GetDisplayList(long nodeId, string? layerId, DisplayListFormat format)
    {
        var frame = _pipeline.Frame;
        var info = new RenderDisplayListInfo { Bounds = frame.Bounds, CommandCount = frame.CommandCount };
        switch (format)
        {
            case DisplayListFormat.Binary:
                info.Binary = frame.CommandBytes.ToArray();
                break;
            case DisplayListFormat.Commands:
                info.Commands = EnumerateCommands(frame, nodeId);
                break;
        }
        return info;
    }

    static List<RenderDisplayListCommand> EnumerateCommands(DisplayList list, long filterNode)
    {
        var result = new List<RenderDisplayListCommand>(list.CommandCount);
        var reader = list.GetReader();
        long node = 0;
        while (reader.MoveNext())
        {
            var op = reader.Op;
            if (op == DrawOp.Annotation)
            {
                node = reader.Read<AnnotationCmd>().ElementId;
                continue;
            }
            var bounds = TryBounds(ref reader);
            if (filterNode == 0 || node == filterNode)
                result.Add(new RenderDisplayListCommand(reader.Index, op.ToString(), Summary(op, bounds))
                {
                    Bounds = bounds,
                    NodeId = node,
                });
        }
        return result;
    }

    static string Summary(DrawOp op, Rect? bounds) => bounds is { } r
        ? string.Format(CultureInfo.InvariantCulture, "{0} ({1:0.##},{2:0.##} {3:0.##}x{4:0.##})", op, r.X, r.Y, r.Width, r.Height)
        : op.ToString();

    static Rect? TryBounds(ref DisplayListReader reader)
    {
        switch (reader.Op)
        {
            case DrawOp.FillEllipse: return reader.Read<FillEllipseCmd>().Rect;
            case DrawOp.FillCircleInstances:
            {
                var bounds = Rect.Empty;
                foreach (var circle in reader.GetCircleInstances()) bounds = bounds.Union(circle.Bounds);
                return bounds;
            }
            case DrawOp.DrawCurve:
            {
                var c = reader.Read<DrawCurveCmd>();
                var box = c.Bounds;
                if ((c.Parts & CurveFlags.Fill) != 0)
                    box = Rect.FromLTRB(box.Left, Math.Min(box.Top, c.Baseline), box.Right, Math.Max(box.Bottom, c.Baseline));
                if ((c.Parts & CurveFlags.Stroke) != 0)
                    box = box.Union(c.Bounds.Inflate(reader.GetResource<Stroke>(c.StrokeRef).Outset));
                return box;
            }
            case DrawOp.DrawLines:
            {
                var bounds = Rect.Empty;
                var stroke = reader.GetResource<Stroke>(reader.Read<DrawPolylineCmd>().StrokeRef);
                foreach (var line in reader.GetLines()) bounds = bounds.Union(line.Bounds.Inflate(stroke.Outset));
                return bounds;
            }
            case DrawOp.FillRoundRects:
            case DrawOp.FillRects:
            {
                var bounds = Rect.Empty;
                foreach (var rect in reader.GetRects()) bounds = bounds.Union(rect);
                return bounds;
            }
            case DrawOp.FillCircleUnion:
            case DrawOp.FillCircles:
            case DrawOp.DrawPolyline:
            {
                var points = reader.GetPoints();
                if (points.IsEmpty) return null;
                float l = points[0].X, t = points[0].Y, r = l, b = t;
                foreach (var p in points)
                {
                    l = Math.Min(l, p.X); t = Math.Min(t, p.Y);
                    r = Math.Max(r, p.X); b = Math.Max(b, p.Y);
                }
                float outset = reader.Op != DrawOp.DrawPolyline ? reader.Read<FillBatchCmd>().Radius
                    : reader.GetResource<Stroke>(reader.Read<DrawPolylineCmd>().StrokeRef).Outset;
                return Rect.FromLTRB(l, t, r, b).Inflate(outset);
            }
            case DrawOp.FillRect: return reader.Read<FillRectCmd>().Rect;
            case DrawOp.FillRoundRect: return reader.Read<FillRoundRectCmd>().Shape.Rect;
            case DrawOp.StrokeRect: return reader.Read<StrokeRectCmd>().Rect;
            case DrawOp.StrokeRoundRect: return reader.Read<StrokeRoundRectCmd>().Shape.Rect;
            case DrawOp.ClipRect: return reader.Read<ClipRectCmd>().Rect;
            case DrawOp.ClipRoundRect: return reader.Read<ClipRoundRectCmd>().Shape.Rect;
            case DrawOp.DrawBoxShadow: return reader.Read<BoxShadowCmd>().Shape.Rect;
            case DrawOp.DrawBackdrop: return reader.Read<DrawBackdropCmd>().Shape.Rect;
            case DrawOp.DrawImage: return reader.Read<DrawImageCmd>().Dst;
            case DrawOp.DrawVertices: return reader.GetVertexMesh(reader.Read<DrawVerticesCmd>()).Bounds;
            case DrawOp.DrawLine:
            {
                var c = reader.Read<DrawLineCmd>();
                return Rect.FromLTRB(Math.Min(c.P0.X, c.P1.X), Math.Min(c.P0.Y, c.P1.Y), Math.Max(c.P0.X, c.P1.X), Math.Max(c.P0.Y, c.P1.Y));
            }
            case DrawOp.PushLayer:
            {
                var c = reader.Read<PushLayerCmd>();
                return c.HasBounds != 0 ? c.Bounds : (Rect?)null;
            }
            case DrawOp.DrawDisplayList:
            {
                var c = reader.Read<DrawDisplayListCmd>();
                return reader.GetResource<DisplayList>(c.DisplayListRef).Bounds;
            }
            case DrawOp.DrawGlyphRun:
            {
                var c = reader.Read<DrawGlyphRunCmd>();
                var run = reader.GetGlyphRun(c);
                return run.Bounds.Offset(c.Origin.X, c.Origin.Y);
            }
            case DrawOp.DrawGlyphRunInline:
            {
                var c = reader.Read<DrawGlyphRunInlineCmd>();
                var face = reader.GetInlineGlyphRun(in c, out var xs, out _);
                if (xs.IsEmpty) return null;
                float minX = xs[0], maxX = xs[xs.Length - 1];
                return AwAUI.Graphics.Text.GlyphRun.ComputeHorizontalBounds(face, c.Size, c.RunFlags, minX, maxX).Offset(c.Origin.X, c.Origin.Y);
            }
            case DrawOp.DrawLiveTextSlot:
            {
                _ = reader.Read<DrawLiveTextSlotCmd>();
                return null;
            }
            case DrawOp.FillPath: return reader.GetResource<VectorPath>(reader.Read<FillPathCmd>().PathRef).Bounds;
            case DrawOp.StrokePath: return reader.GetResource<VectorPath>(reader.Read<StrokePathCmd>().PathRef).Bounds;
            default: return null;
        }
    }

    public override byte[]? Replay(string layerId, int toCommand, float scale)
    {
        if (layerId != "root") return null;
        var frame = _pipeline.Frame;
        if (frame.IsEmpty) return null;
        var truncated = DisplayListSlicing.TruncateBalanced(frame, toCommand);
        if (truncated.IsEmpty) return null;
        return RenderPng(truncated, scale, null);
    }

    public override byte[]? CaptureScreenshot(long nodeId, float scale)
    {
        var frame = _pipeline.Frame;
        if (frame.IsEmpty) return null;
        Rect? crop = null;
        if (nodeId != 0)
        {
            var box = _tree.GetBoxModel(nodeId);
            if (box is null) return null;
            crop = BoundsOf(box.Border);
        }
        return RenderPng(frame, scale, crop);
    }

    static Rect BoundsOf(in Quad q) => Rect.FromLTRB(
        Math.Min(Math.Min(q.P1.X, q.P2.X), Math.Min(q.P3.X, q.P4.X)),
        Math.Min(Math.Min(q.P1.Y, q.P2.Y), Math.Min(q.P3.Y, q.P4.Y)),
        Math.Max(Math.Max(q.P1.X, q.P2.X), Math.Max(q.P3.X, q.P4.X)),
        Math.Max(Math.Max(q.P1.Y, q.P2.Y), Math.Max(q.P3.Y, q.P4.Y)));

    byte[]? RenderPng(DisplayList list, float scale, Rect? crop)
    {
        var viewport = _pipeline.Viewport;
        if (!(viewport.Width > 0) || !(viewport.Height > 0)) return null;
        double s = scale;
        if (!(s > 0)) s = 1;
        if (s > 8) s = 8;
        var full = PixelSize.FromSize(viewport, s);
        if (full.IsEmpty) return null;
        using var target = _backend.CreateOffscreenTarget(full, s);
        target.Render(list, new RenderOptions(_getClearColor?.Invoke() ?? Color.White, visualSlots: _pipeline.VisualSlots));
        var fullRect = new PixelRect(0, 0, full.Width, full.Height);
        var rect = fullRect;
        if (crop is { } c && c.IsFinite)
        {
            int x = (int)Math.Floor(c.X * s);
            int y = (int)Math.Floor(c.Y * s);
            int right = (int)Math.Ceiling(c.Right * s);
            int bottom = (int)Math.Ceiling(c.Bottom * s);
            rect = new PixelRect(x, y, right - x, bottom - y).Intersect(fullRect);
        }
        if (rect.IsEmpty) return null;
        var rgba = new byte[checked(rect.Width * rect.Height * 4)];
        target.ReadPixels(rect, rgba, PixelFormat.Rgba8888);
        using var bitmap = Bitmap.FromRgbaUnpremultiplied(rgba, new PixelSize(rect.Width, rect.Height));
        return PngCodec.Encode(bitmap);
    }

    public override bool TrySetDebugOption(string name, bool value) => false;

    public override RenderStatsInfo GetStats()
    {
        string[] degradations;
        lock (_degradations) degradations = _degradations.ToArray();
        return new RenderStatsInfo
        {
            Layers = 1,
            TextureBytes = _backend.GetCacheMetrics()?.TotalTextureBytes,
            AtlasPages = null,
            DrawCalls = _pipeline.Frame.CommandCount,
            Batches = null,
            Degradations = degradations,
        };
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend.Degraded -= OnDegraded;
    }
}
