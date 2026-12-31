using System;
using System.Buffers;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

// 索引三角形网格绘制（DrawOp.DrawVertices，#324）：
// - 设备支持 GpuPipelineKind.TriangleMesh 时，将每个三角形展开为 144B 的 GpuTriangleInstance，
//   以 DrawInstanced(3, count, first) 一次性提交；可选位图纹理复用 ImageTextures 并绑定到槽 1。
// - 设备不支持 TriangleMesh 时，退回纯 C# VerticesRasterizer 光栅化到临时位图再以 DrawImage 合成，保证全后端可用。
internal sealed partial class FrameRecorder
{
    void DrawVertices(in DrawVerticesCmd c, VertexMesh mesh, Bitmap? image)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty || mesh.IsEmpty) return;

        float opacity = Math.Clamp(c.Opacity * _state.Opacity, 0f, 1f);
        if (opacity <= 0f && c.BlendMode == BlendMode.SrcOver) return;

        if (image is not null && image.IsDisposed)
        {
            Degrade("DrawVertices with a disposed bitmap ignored.");
            return;
        }

        if (!_supportsTriangleMesh)
        {
            DrawVerticesSoftwareFallback(in c, mesh, image, clip);
            return;
        }

        var ctm = _state.Ctm;
        var clipBounds = clip.Bounds;

        bool hasTexture = image is not null && !mesh.TexCoords.IsEmpty && image.Width > 0 && image.Height > 0;
        ImageTextures.Entry? textureEntry = null;
        float texScaleX = 0f, texScaleY = 0f;
        Vector4 texClamp = default;
        if (hasTexture)
        {
            if (_images is null)
            {
                Degrade("DrawVertices with texture is not supported without ImageTextures; ignored.");
                return;
            }
            if (!TryGetMeshTexture(image!, out textureEntry, out int levelW, out int levelH))
                return;
            texScaleX = levelW;
            texScaleY = levelH;
            texClamp = new Vector4(0f, 0f, Math.Max(0, levelW - 1), Math.Max(0, levelH - 1));
        }

        int vertexCount = mesh.VertexCount;
        Vector2[]? rentedPos = null;
        Vector4[]? rentedCol = null;

        try
        {
            rentedPos = ArrayPool<Vector2>.Shared.Rent(vertexCount);
            var screenPos = rentedPos.AsSpan(0, vertexCount);
            var positions = mesh.Positions;
            for (int i = 0; i < vertexCount; i++)
            {
                Point p = positions[i];
                screenPos[i] = Vector2.Transform(new Vector2(p.X, p.Y), ctm);
            }

            bool hasColors = !mesh.Colors.IsEmpty;
            Color tint = c.Tint;
            Vector4 uniformColor = PremultiplyColor(tint);
            Span<Vector4> vertexColors = default;
            if (hasColors)
            {
                rentedCol = ArrayPool<Vector4>.Shared.Rent(vertexCount);
                vertexColors = rentedCol.AsSpan(0, vertexCount);
                var colors = mesh.Colors;
                for (int i = 0; i < vertexCount; i++)
                {
                    Color vc = colors[i];
                    vertexColors[i] = PremultiplyColor(new Color(vc.R * tint.R, vc.G * tint.G, vc.B * tint.B, vc.A * tint.A));
                }
            }

            Vector4 clipVec = default;
            AtlasPage? clipKey = null;
            if (clip.HasMask)
            {
                if (!ClipSlot(clip, out var slot)) return;
                clipVec = new Vector4(slot.X - clip.MaskRect.X, slot.Y - clip.MaskRect.Y, 1f, 0f);
                clipKey = slot.Page;
            }
            if (clip.ShapeIndex >= 0) clipVec.W = clip.ShapeIndex + 1;

            bool readsDst = c.BlendMode != BlendMode.SrcOver;
            uint flags = (hasTexture ? 1u : 0u) | (c.Sampling == ImageSampling.Linear ? 2u : 0u);
            var drawParams = new Vector4(opacity, readsDst ? (uint)c.BlendMode + 1 : 0f, flags, 0f);
            var texCoords = mesh.TexCoords;

            int firstIdx = _graph.TriangleInstanceCount;
            int emitted = 0;
            int drawMinX = int.MaxValue, drawMinY = int.MaxValue;
            int drawMaxX = int.MinValue, drawMaxY = int.MinValue;

            int triCount = mesh.TriangleCount;
            for (int t = 0; t < triCount; t++)
            {
                if (!mesh.TryGetTriangle(t, out int i0, out int i1, out int i2)) continue;

                Vector2 p0 = screenPos[i0];
                Vector2 p1 = screenPos[i1];
                Vector2 p2 = screenPos[i2];
                if (!float.IsFinite(p0.X) || !float.IsFinite(p0.Y)
                    || !float.IsFinite(p1.X) || !float.IsFinite(p1.Y)
                    || !float.IsFinite(p2.X) || !float.IsFinite(p2.Y))
                    continue;

                float area2 = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
                if (MathF.Abs(area2) <= 1e-5f) continue;

                int minX = Math.Max(clipBounds.X, (int)MathF.Floor(MathF.Min(p0.X, MathF.Min(p1.X, p2.X))));
                int minY = Math.Max(clipBounds.Y, (int)MathF.Floor(MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y))));
                int maxX = Math.Min(clipBounds.Right, (int)MathF.Ceiling(MathF.Max(p0.X, MathF.Max(p1.X, p2.X))));
                int maxY = Math.Min(clipBounds.Bottom, (int)MathF.Ceiling(MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y))));
                if (minX >= maxX || minY >= maxY) continue;

                if (_graph.TotalInstanceCount >= MaxInstancesPerFrame)
                {
                    Degrade($"Frame exceeded the GPU instance limit of {MaxInstancesPerFrame}; remaining DrawVertices triangles skipped.");
                    break;
                }

                Point uv0 = hasTexture ? texCoords[i0] : default;
                Point uv1 = hasTexture ? texCoords[i1] : default;
                Point uv2 = hasTexture ? texCoords[i2] : default;

                var tri = new GpuTriangleInstance
                {
                    V0 = new Vector4(p0.X, p0.Y, uv0.X * texScaleX, uv0.Y * texScaleY),
                    V1 = new Vector4(p1.X, p1.Y, uv1.X * texScaleX, uv1.Y * texScaleY),
                    V2 = new Vector4(p2.X, p2.Y, uv2.X * texScaleX, uv2.Y * texScaleY),
                    C0 = hasColors ? vertexColors[i0] : uniformColor,
                    C1 = hasColors ? vertexColors[i1] : uniformColor,
                    C2 = hasColors ? vertexColors[i2] : uniformColor,
                    TexClamp = texClamp,
                    Clip = clipVec,
                    Params = drawParams,
                };
                _graph.AddTriangle(in tri);
                emitted++;

                if (minX < drawMinX) drawMinX = minX;
                if (minY < drawMinY) drawMinY = minY;
                if (maxX > drawMaxX) drawMaxX = maxX;
                if (maxY > drawMaxY) drawMaxY = maxY;
            }

            if (emitted == 0) return;

            var drawBounds = new PixelRect(drawMinX, drawMinY, drawMaxX - drawMinX, drawMaxY - drawMinY);
            _instancePixels += (long)drawBounds.Width * drawBounds.Height;
            if (MayReduceAlpha(c.BlendMode) && ReferenceEquals(_target, _graph.Main) && _targetStartedOpaque)
                MarkNonOpaque(drawBounds);
            if (ReferenceEquals(_target, _graph.Main) && _cachedBackdropTarget is not null)
                _dirtySinceBackdrop = _dirtySinceBackdrop.IsEmpty ? drawBounds : _dirtySinceBackdrop.Union(drawBounds);

            LutSource lut = textureEntry is { } te ? new LutSource(te) : default;
            if (!readsDst)
            {
                _target.Ops.Add(_graph.RentDrawOp(
                    firstIdx, emitted, default, lut, clipKey,
                    GpuBlendState.PremultipliedOver, null, GpuPipelineKind.TriangleMesh, drawBounds));
            }
            else
            {
                var copy = _graph.RentDstCopyOp(drawBounds);
                _target.Ops.Add(copy);
                _target.Ops.Add(_graph.RentDrawOp(
                    firstIdx, emitted, default, lut, clipKey,
                    GpuBlendState.Replace, copy, GpuPipelineKind.TriangleMesh, drawBounds));
            }
        }
        finally
        {
            if (rentedPos is not null) ArrayPool<Vector2>.Shared.Return(rentedPos);
            if (rentedCol is not null) ArrayPool<Vector4>.Shared.Return(rentedCol);
        }
    }

    bool TryGetMeshTexture(Bitmap image, out ImageTextures.Entry? entry, out int levelW, out int levelH)
    {
        entry = null;
        levelW = image.Width;
        levelH = image.Height;
        var full = new PixelRect(0, 0, image.Width, image.Height);
        int level = 0;
        while (level <= ImagePlan.MaxLevel && !LevelFits(full, level)) level++;
        if (level > ImagePlan.MaxLevel)
        {
            Degrade("DrawVertices texture too large for a GPU texture; skipped.");
            return false;
        }
        ImagePlan.LevelSize(full, level, out levelW, out levelH);
        var dummyCmd = new DrawImageCmd(-1, new Rect(0, 0, image.Width, image.Height), new Rect(0, 0, levelW, levelH), ImageSampling.Linear, 1f);
        if (!ImagePlan.TryCreate(dummyCmd, image.Width, image.Height, Matrix3x2.Identity, level, out var plan, maxLevel: level))
            return false;
        long work = 0;
        entry = _images!.Get(image, plan, full, ref work, out var failure);
        _rasterizer.Work += work;
        if (entry is null)
        {
            Degrade(failure!);
            return false;
        }
        return true;
    }

    void DrawVerticesSoftwareFallback(in DrawVerticesCmd c, VertexMesh mesh, Bitmap? image, ClipInfo clip)
    {
        var devBounds = PixelRect.RoundOut(mesh.Bounds.TransformBounds(_state.Ctm)).Intersect(clip.Bounds);
        if (devBounds.IsEmpty) return;
        if (_images is null)
        {
            Degrade("GPU device does not support TriangleMesh and ImageTextures is unavailable; DrawVertices skipped.");
            return;
        }
        if (!_images.FitsSize(devBounds.Width, devBounds.Height))
        {
            Degrade("GPU device does not support TriangleMesh and mesh bounds exceed texture limit; DrawVertices skipped.");
            return;
        }
        using var scratch = new Bitmap(new PixelSize(devBounds.Width, devBounds.Height), PixelFormat.Rgba8888);
        var localCmd = new DrawVerticesCmd(c.MeshRef, c.ImageRef, c.Tint, c.Opacity, BlendMode.SrcOver, c.Sampling);
        var ctm = _state.Ctm;
        VerticesRasterizer.Rasterize(
            mesh, image, in localCmd, in ctm, _state.Opacity,
            scratch, devBounds.X, devBounds.Y,
            new ClipState(devBounds), _workBudget,
            out var written, out long work, out _);
        _rasterizer.Work += work;
        if (written.IsEmpty) return;

        var imgCmd = new DrawImageCmd(-1, new Rect(0, 0, scratch.Width, scratch.Height),
            new Rect(devBounds.X, devBounds.Y, devBounds.Width, devBounds.Height), ImageSampling.Nearest, 1f);
        var savedState = _state;
        _state = new State(Matrix3x2.Identity, savedState.Clip, 1f);
        try
        {
            if (c.BlendMode == BlendMode.SrcOver)
            {
                DrawImage(in imgCmd, scratch, aa: false);
            }
            else
            {
                // 非 SrcOver 混合模式由软件回退层独立隔离绘制
                PushLayer(new PushLayerCmd { Opacity = 1f, BlendMode = c.BlendMode, HasBounds = 0 }, isolate: true, filter: null);
                DrawImage(in imgCmd, scratch, aa: false);
                PopLayer();
            }
        }
        finally
        {
            _state = savedState;
        }
    }

    static Vector4 PremultiplyColor(Color c)
    {
        float a = Math.Clamp(c.A, 0f, 1f);
        return new Vector4(
            Math.Clamp(c.R, 0f, 1f) * a,
            Math.Clamp(c.G, 0f, 1f) * a,
            Math.Clamp(c.B, 0f, 1f) * a,
            a);
    }
}
