using System;
using System.Buffers;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// 索引三角形网格（<see cref="DrawOp.DrawVertices"/>，#324）的纯 C# 扫描线光栅化器：
/// 采用与 GPU 一致的 top-left 填充规则消除相邻三角形共享内边接缝，支持顶点色重心插值、可选位图纹理
/// （<see cref="ImageSampling.Nearest"/> / <see cref="ImageSampling.Linear"/>）、全局染色、<see cref="ClipState"/>
/// 蒙版裁剪、不透明度与全部 27 种 <see cref="BlendMode"/>。
/// </summary>
internal static class VerticesRasterizer
{
    const float Inv255 = 1f / 255f;

    public static unsafe void Rasterize(
        VertexMesh mesh,
        Bitmap? texture,
        in DrawVerticesCmd cmd,
        in Matrix3x2 ctm,
        float stateOpacity,
        Bitmap destination,
        int dstOffsetX,
        int dstOffsetY,
        ClipState clip,
        long remainingWork,
        out PixelRect writtenBounds,
        out long workPixels,
        out bool exceededBudget)
    {
        writtenBounds = default;
        workPixels = 0;
        exceededBudget = false;

        if (clip.IsEmpty || mesh.IsEmpty) return;
        float opacity = Math.Clamp(cmd.Opacity * stateOpacity, 0f, 1f);
        if (opacity <= 0f && cmd.BlendMode == BlendMode.SrcOver) return;

        bool hasTexture = texture is not null && !texture.IsDisposed && !mesh.TexCoords.IsEmpty && texture.Width > 0 && texture.Height > 0;
        int texW = hasTexture ? texture!.Width : 0;
        int texH = hasTexture ? texture!.Height : 0;
        bool texBgra = hasTexture && texture!.Format == PixelFormat.Bgra8888;
        bool linear = cmd.Sampling == ImageSampling.Linear;
        byte* texBase = hasTexture ? (byte*)texture!.Address : null;
        int texRowBytes = hasTexture ? texture!.RowBytes : 0;

        int vertexCount = mesh.VertexCount;
        Vector2[]? rentedPos = null;
        Vector4[]? rentedCol = null;
        Vector4[]? rentedSrc = null;
        float[]? rentedCov = null;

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
            Color tint = cmd.Tint;
            Vector4 uniformColor = Premultiply(tint);
            Span<Vector4> vertexColors = default;
            if (hasColors)
            {
                rentedCol = ArrayPool<Vector4>.Shared.Rent(vertexCount);
                vertexColors = rentedCol.AsSpan(0, vertexCount);
                var colors = mesh.Colors;
                for (int i = 0; i < vertexCount; i++)
                {
                    Color c = colors[i];
                    var modulated = new Color(c.R * tint.R, c.G * tint.G, c.B * tint.B, c.A * tint.A);
                    vertexColors[i] = Premultiply(modulated);
                }
            }

            var texCoords = mesh.TexCoords;
            bool dstBgra = destination.Format == PixelFormat.Bgra8888;
            var clipBounds = clip.Bounds;
            int maxSpanWidth = Math.Max(1, clipBounds.Width);
            rentedSrc = ArrayPool<Vector4>.Shared.Rent(maxSpanWidth);
            rentedCov = ArrayPool<float>.Shared.Rent(maxSpanWidth);

            int writtenMinX = int.MaxValue, writtenMinY = int.MaxValue;
            int writtenMaxX = int.MinValue, writtenMaxY = int.MinValue;

            int triCount = mesh.TriangleCount;
            for (int t = 0; t < triCount; t++)
            {
                if (!mesh.TryGetTriangle(t, out int i0, out int i1, out int i2)) continue;

                Vector2 p0 = screenPos[i0];
                Vector2 p1 = screenPos[i1];
                Vector2 p2 = screenPos[i2];
                if (!IsFinite(p0) || !IsFinite(p1) || !IsFinite(p2)) continue;

                float area2 = (p1.X - p0.X) * (p2.Y - p0.Y) - (p2.X - p0.X) * (p1.Y - p0.Y);
                if (MathF.Abs(area2) <= 1e-5f) continue;

                // 统一为屏幕坐标（Y 向下）顺时针绕向（area2 > 0）
                if (area2 < 0f)
                {
                    (p1, p2) = (p2, p1);
                    (i1, i2) = (i2, i1);
                    area2 = -area2;
                }

                float minXf = MathF.Min(p0.X, MathF.Min(p1.X, p2.X));
                float maxXf = MathF.Max(p0.X, MathF.Max(p1.X, p2.X));
                float minYf = MathF.Min(p0.Y, MathF.Min(p1.Y, p2.Y));
                float maxYf = MathF.Max(p0.Y, MathF.Max(p1.Y, p2.Y));

                int x0 = Math.Max(clipBounds.X, (int)MathF.Floor(minXf));
                int x1 = Math.Min(clipBounds.Right, (int)MathF.Ceiling(maxXf));
                int y0 = Math.Max(clipBounds.Y, (int)MathF.Floor(minYf));
                int y1 = Math.Min(clipBounds.Bottom, (int)MathF.Ceiling(maxYf));
                if (x0 >= x1 || y0 >= y1) continue;

                long boxPixels = (long)(x1 - x0) * (y1 - y0);
                workPixels += boxPixels;
                if (workPixels > remainingWork)
                {
                    exceededBudget = true;
                    break;
                }

                float invArea = 1f / area2;

                // 边函数 E_ab(x, y) = (bx - ax)*(y - ay) - (by - ay)*(x - ax)
                // 对顺时针三角形：内部满足 E_01 >= 0, E_12 >= 0, E_20 >= 0
                float dx01 = p1.X - p0.X, dy01 = p1.Y - p0.Y;
                float dx12 = p2.X - p1.X, dy12 = p2.Y - p1.Y;
                float dx20 = p0.X - p2.X, dy20 = p0.Y - p2.Y;

                bool tl01 = IsTopLeft(dx01, dy01);
                bool tl12 = IsTopLeft(dx12, dy12);
                bool tl20 = IsTopLeft(dx20, dy20);

                Vector4 c0 = hasColors ? vertexColors[i0] : uniformColor;
                Vector4 c1 = hasColors ? vertexColors[i1] : uniformColor;
                Vector4 c2 = hasColors ? vertexColors[i2] : uniformColor;

                float u0 = 0, v0 = 0, u1 = 0, v1 = 0, u2 = 0, v2 = 0;
                if (hasTexture)
                {
                    Point uv0 = texCoords[i0], uv1 = texCoords[i1], uv2 = texCoords[i2];
                    u0 = uv0.X * texW; v0 = uv0.Y * texH;
                    u1 = uv1.X * texW; v1 = uv1.Y * texH;
                    u2 = uv2.X * texW; v2 = uv2.Y * texH;
                }

                float startPx = x0 + 0.5f;
                float startPy = y0 + 0.5f;

                float rowE01 = dx01 * (startPy - p0.Y) - dy01 * (startPx - p0.X);
                float rowE12 = dx12 * (startPy - p1.Y) - dy12 * (startPx - p1.X);
                float rowE20 = dx20 * (startPy - p2.Y) - dy20 * (startPx - p2.X);

                for (int y = y0; y < y1; y++)
                {
                    float e01 = rowE01;
                    float e12 = rowE12;
                    float e20 = rowE20;

                    int runStart = -1;
                    int runEnd = -1;

                    // 找出本扫描线上落入三角形内的连续区间 [runStart, runEnd)
                    for (int x = x0; x < x1; x++)
                    {
                        bool inside = (e01 > 0f || (e01 == 0f && tl01))
                            && (e12 > 0f || (e12 == 0f && tl12))
                            && (e20 > 0f || (e20 == 0f && tl20));
                        if (inside)
                        {
                            if (runStart < 0) runStart = x;
                            runEnd = x + 1;
                        }
                        else if (runStart >= 0)
                        {
                            break;
                        }
                        e01 -= dy01;
                        e12 -= dy12;
                        e20 -= dy20;
                    }

                    if (runStart >= 0)
                    {
                        int spanLen = runEnd - runStart;
                        int offset = runStart - x0;
                        float ce01 = rowE01 - dy01 * offset;
                        float ce12 = rowE12 - dy12 * offset;
                        float ce20 = rowE20 - dy20 * offset;

                        var srcSpan = rentedSrc.AsSpan(0, spanLen);
                        var covSpan = rentedCov.AsSpan(0, spanLen);
                        covSpan.Fill(opacity);

                        for (int i = 0; i < spanLen; i++)
                        {
                            float w0 = ce12 * invArea;
                            float w1 = ce20 * invArea;
                            float w2 = ce01 * invArea;

                            Vector4 col = hasColors
                                ? c0 * w0 + c1 * w1 + c2 * w2
                                : uniformColor;

                            if (hasTexture)
                            {
                                float tx = u0 * w0 + u1 * w1 + u2 * w2;
                                float ty = v0 * w0 + v1 * w1 + v2 * w2;
                                Vector4 texel = linear
                                    ? SampleBilinear(texBase, texRowBytes, texW, texH, texBgra, tx, ty)
                                    : SampleNearest(texBase, texRowBytes, texW, texH, texBgra, tx, ty);
                                col *= texel;
                            }

                            srcSpan[i] = Vector4.Clamp(col, Vector4.Zero, Vector4.One);
                            ce01 -= dy01;
                            ce12 -= dy12;
                            ce20 -= dy20;
                        }

                        if (clip.HasMaskAt(y))
                            clip.Apply(y, runStart, covSpan);

                        var dstRow = destination.GetRow(y - dstOffsetY).Slice((runStart - dstOffsetX) * 4, spanLen * 4);
                        Blender.BlendRow(dstRow, dstBgra, srcSpan, covSpan, cmd.BlendMode);

                        if (runStart < writtenMinX) writtenMinX = runStart;
                        if (runEnd > writtenMaxX) writtenMaxX = runEnd;
                        if (y < writtenMinY) writtenMinY = y;
                        if (y + 1 > writtenMaxY) writtenMaxY = y + 1;
                    }

                    rowE01 += dx01;
                    rowE12 += dx12;
                    rowE20 += dx20;
                }
            }

            if (writtenMinX < writtenMaxX && writtenMinY < writtenMaxY)
                writtenBounds = new PixelRect(writtenMinX, writtenMinY, writtenMaxX - writtenMinX, writtenMaxY - writtenMinY);
        }
        finally
        {
            if (hasTexture) GC.KeepAlive(texture);
            GC.KeepAlive(destination);
            if (rentedPos is not null) ArrayPool<Vector2>.Shared.Return(rentedPos);
            if (rentedCol is not null) ArrayPool<Vector4>.Shared.Return(rentedCol);
            if (rentedSrc is not null) ArrayPool<Vector4>.Shared.Return(rentedSrc);
            if (rentedCov is not null) ArrayPool<float>.Shared.Return(rentedCov);
        }
    }

    static bool IsTopLeft(float dx, float dy) => dy < 0f || (dy == 0f && dx > 0f);

    static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);

    static Vector4 Premultiply(Color c)
    {
        float a = Math.Clamp(c.A, 0f, 1f);
        return new Vector4(
            Math.Clamp(c.R, 0f, 1f) * a,
            Math.Clamp(c.G, 0f, 1f) * a,
            Math.Clamp(c.B, 0f, 1f) * a,
            a);
    }

    static unsafe Vector4 SampleNearest(byte* basePtr, int rowBytes, int w, int h, bool bgra, float tx, float ty)
    {
        int x = Math.Clamp((int)MathF.Floor(tx), 0, w - 1);
        int y = Math.Clamp((int)MathF.Floor(ty), 0, h - 1);
        return ReadPixel(basePtr + y * rowBytes + x * 4, bgra);
    }

    static unsafe Vector4 SampleBilinear(byte* basePtr, int rowBytes, int w, int h, bool bgra, float tx, float ty)
    {
        float cx = Math.Clamp(tx, 0.5f, w - 0.5f) - 0.5f;
        float cy = Math.Clamp(ty, 0.5f, h - 0.5f) - 0.5f;
        int x0 = (int)MathF.Floor(cx);
        int y0 = (int)MathF.Floor(cy);
        float fx = cx - x0;
        float fy = cy - y0;
        int x1 = Math.Min(x0 + 1, w - 1);
        int y1 = Math.Min(y0 + 1, h - 1);
        x0 = Math.Clamp(x0, 0, w - 1);
        y0 = Math.Clamp(y0, 0, h - 1);

        byte* row0 = basePtr + y0 * rowBytes;
        byte* row1 = basePtr + y1 * rowBytes;
        Vector4 p00 = ReadPixel(row0 + x0 * 4, bgra);
        Vector4 p10 = ReadPixel(row0 + x1 * 4, bgra);
        Vector4 p01 = ReadPixel(row1 + x0 * 4, bgra);
        Vector4 p11 = ReadPixel(row1 + x1 * 4, bgra);
        Vector4 top = p00 + (p10 - p00) * fx;
        Vector4 bot = p01 + (p11 - p01) * fx;
        return top + (bot - top) * fy;
    }

    static unsafe Vector4 ReadPixel(byte* p, bool bgra) =>
        bgra
            ? new Vector4(p[2] * Inv255, p[1] * Inv255, p[0] * Inv255, p[3] * Inv255)
            : new Vector4(p[0] * Inv255, p[1] * Inv255, p[2] * Inv255, p[3] * Inv255);
}
