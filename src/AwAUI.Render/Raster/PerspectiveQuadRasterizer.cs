using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Raster;

/// <summary>
/// 齐次透视投影四边形（<see cref="DrawOp.PushPerspectiveLayer"/>）的几何投影、近平面裁剪与纯 C# CPU 光栅化器。
/// 几何投影、背面剔除、Sutherland–Hodgman 近平面裁剪与凸四边形拆分由软件后端与 GPU 后端共用，确保语义一致。
/// </summary>
internal static class PerspectiveQuadRasterizer
{
    /// <summary>近平面裁剪阈值（与 <see cref="GpuPerspectiveQuadInstance"/> 契约一致）。</summary>
    public const float NearPlaneW = 1e-4f;

    /// <summary>齐次顶点（设备像素齐次坐标 + 未除 w 的源纹理纹素坐标）。</summary>
    internal readonly struct ClipVertex
    {
        public readonly float Px;
        public readonly float Py;
        public readonly float Pz;
        public readonly float W;
        public readonly float U;
        public readonly float V;

        public ClipVertex(float px, float py, float pz, float w, float u, float v)
        {
            Px = px;
            Py = py;
            Pz = pz;
            W = w;
            U = u;
            V = v;
        }
    }

    public static bool IsFinite(in Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    /// <summary>
    /// 将局部 4×4 透视变换与外层 2D <paramref name="outerCtm"/> 合并为统一的 4×4 矩阵（行向量约定）。
    /// </summary>
    public static Matrix4x4 CombineTransform(in Matrix4x4 perspective, in Matrix3x2 outerCtm)
    {
        var ctm4 = new Matrix4x4(
            outerCtm.M11, outerCtm.M12, 0f, 0f,
            outerCtm.M21, outerCtm.M22, 0f, 0f,
            0f, 0f, 1f, 0f,
            outerCtm.M31, outerCtm.M32, 0f, 1f);
        return perspective * ctm4;
    }

    /// <summary>
    /// 把局部矩形四角经 <paramref name="transform"/> 与 <paramref name="outerCtm"/> 投影到齐次设备空间，
    /// 按 <c>w &gt;= NearPlaneW</c> 执行 Sutherland–Hodgman 裁剪，并按投影后屏幕空间有符号面积做背面判定。
    /// 返回裁剪后的凸多边形顶点数（0 表示不可见/被剔除，否则为 3..5；顶点写入 <paramref name="output"/>，长度至少 6）。
    /// </summary>
    public static int ProjectAndClip(
        Rect localRect,
        int sourceOffsetX,
        int sourceOffsetY,
        float layerScale,
        in Matrix4x4 transform,
        in Matrix3x2 outerCtm,
        bool backfaceHidden,
        Span<ClipVertex> output,
        out PixelRect screenBounds,
        out bool frontFacing)
    {
        screenBounds = default;
        frontFacing = false;
        if (!localRect.IsFinite || localRect.IsEmpty || !IsFinite(in transform) || !(layerScale > 0f))
            return 0;

        var m = CombineTransform(in transform, in outerCtm);
        if (!IsFinite(in m)) return 0;

        float x0 = localRect.Left, y0 = localRect.Top;
        float x1 = localRect.Right, y1 = localRect.Bottom;
        float u0 = x0 * layerScale - sourceOffsetX;
        float v0 = y0 * layerScale - sourceOffsetY;
        float u1 = x1 * layerScale - sourceOffsetX;
        float v1 = y1 * layerScale - sourceOffsetY;

        // 顺时针环形顺序：TL -> TR -> BR -> BL
        Span<ClipVertex> quad = stackalloc ClipVertex[4];
        quad[0] = ProjectCorner(x0, y0, u0, v0, in m);
        quad[1] = ProjectCorner(x1, y0, u1, v0, in m);
        quad[2] = ProjectCorner(x1, y1, u1, v1, in m);
        quad[3] = ProjectCorner(x0, y1, u0, v1, in m);

        int count = ClipNearPlane(quad, output);
        if (count < 3) return 0;

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        Span<double> sx = stackalloc double[6];
        Span<double> sy = stackalloc double[6];

        for (int i = 0; i < count; i++)
        {
            double invW = 1.0 / output[i].W;
            double px = output[i].Px * invW;
            double py = output[i].Py * invW;
            if (!double.IsFinite(px) || !double.IsFinite(py)) return 0;
            sx[i] = px;
            sy[i] = py;
            if (px < minX) minX = px;
            if (py < minY) minY = py;
            if (px > maxX) maxX = px;
            if (py > maxY) maxY = py;
        }

        // 屏幕空间（Y 向下）有符号面积（2×Area）：正面（TL->TR->BR->BL 顺时针）> 0，背面 < 0，侧视退化 == 0
        double area2 = 0.0;
        for (int i = 1; i + 1 < count; i++)
        {
            double ax = sx[i] - sx[0], ay = sy[i] - sy[0];
            double bx = sx[i + 1] - sx[0], by = sy[i + 1] - sy[0];
            area2 += ax * by - ay * bx;
        }

        if (Math.Abs(area2) <= 1e-9) return 0;
        frontFacing = area2 > 0.0;
        if (backfaceHidden && !frontFacing) return 0;

        // 保守整数包围盒（留出 1px 抗锯齿余量并防止极端近平面投影坐标溢出 int）
        int bx0 = ClampToInt(Math.Floor(minX) - 1.0);
        int by0 = ClampToInt(Math.Floor(minY) - 1.0);
        int bx1 = ClampToInt(Math.Ceiling(maxX) + 1.0);
        int by1 = ClampToInt(Math.Ceiling(maxY) + 1.0);
        if (bx1 <= bx0 || by1 <= by0) return 0;
        screenBounds = PixelRect.FromLTRB(bx0, by0, bx1, by1);
        return count;
    }

    static ClipVertex ProjectCorner(float x, float y, float u, float v, in Matrix4x4 m) =>
        new(
            x * m.M11 + y * m.M21 + m.M41,
            x * m.M12 + y * m.M22 + m.M42,
            x * m.M13 + y * m.M23 + m.M43,
            x * m.M14 + y * m.M24 + m.M44,
            u,
            v);

    /// <summary>Sutherland–Hodgman 齐次近平面裁剪：保留 <c>w &gt;= NearPlaneW</c> 的半空间。</summary>
    static int ClipNearPlane(ReadOnlySpan<ClipVertex> input, Span<ClipVertex> output)
    {
        int outCount = 0;
        int n = input.Length;
        if (n == 0) return 0;

        var prev = input[n - 1];
        bool prevIn = prev.W >= NearPlaneW;

        for (int i = 0; i < n; i++)
        {
            var curr = input[i];
            bool currIn = curr.W >= NearPlaneW;

            if (currIn)
            {
                if (!prevIn)
                    output[outCount++] = IntersectNear(prev, curr);
                output[outCount++] = curr;
            }
            else if (prevIn)
            {
                output[outCount++] = IntersectNear(prev, curr);
            }

            prev = curr;
            prevIn = currIn;
        }

        return outCount;
    }

    static ClipVertex IntersectNear(in ClipVertex a, in ClipVertex b)
    {
        double dw = (double)b.W - a.W;
        double t = Math.Abs(dw) > 1e-12 ? ((double)NearPlaneW - a.W) / dw : 0.0;
        t = Math.Clamp(t, 0.0, 1.0);
        return new ClipVertex(
            (float)(a.Px + t * ((double)b.Px - a.Px)),
            (float)(a.Py + t * ((double)b.Py - a.Py)),
            (float)(a.Pz + t * ((double)b.Pz - a.Pz)),
            NearPlaneW,
            (float)(a.U + t * ((double)b.U - a.U)),
            (float)(a.V + t * ((double)b.V - a.V)));
    }

    /// <summary>
    /// 把裁剪后的凸多边形（3..5 顶点，环形顺序）拆分为 1 个或多个三角形带顺序（0=TL, 1=TR, 2=BL, 3=BR）的
    /// <see cref="GpuPerspectiveQuadInstance"/>（退化三角形通过重复第 4 顶点编码）。
    /// </summary>
    public static int DecomposeToQuadInstances(
        ReadOnlySpan<ClipVertex> poly,
        Vector4 texClamp,
        Vector4 clip,
        Vector4 drawParams,
        Span<GpuPerspectiveQuadInstance> dest)
    {
        int n = poly.Length;
        if (n < 3) return 0;
        int count = 0;
        for (int i = 1; i + 1 < n; i += 2)
        {
            var p0 = poly[0];
            var p1 = poly[i];
            if (i + 2 < n)
            {
                // 凸四边形环形 (p0, p1, p2, p3) -> 三角形带 (V0=p0, V1=p1, V2=p3, V3=p2)
                var p2 = poly[i + 1];
                var p3 = poly[i + 2];
                dest[count++] = MakeInstance(p0, p1, p3, p2, texClamp, clip, drawParams);
            }
            else
            {
                // 三角形 (p0, p1, p2) -> 退化四边形带 (V0=p0, V1=p1, V2=p2, V3=p2)
                var p2 = poly[i + 1];
                dest[count++] = MakeInstance(p0, p1, p2, p2, texClamp, clip, drawParams);
            }
        }
        return count;
    }

    static GpuPerspectiveQuadInstance MakeInstance(
        in ClipVertex v0, in ClipVertex v1, in ClipVertex v2, in ClipVertex v3,
        Vector4 texClamp, Vector4 clip, Vector4 drawParams) =>
        new()
        {
            V0 = new Vector4(v0.Px, v0.Py, v0.U, v0.W),
            V1 = new Vector4(v1.Px, v1.Py, v1.U, v1.W),
            V2 = new Vector4(v2.Px, v2.Py, v2.U, v2.W),
            V3 = new Vector4(v3.Px, v3.Py, v3.U, v3.W),
            VCoord = new Vector4(v0.V, v1.V, v2.V, v3.V),
            TexClamp = texClamp,
            Clip = clip,
            Params = drawParams,
        };

    /// <summary>
    /// 纯 C# 透视校正扫描线光栅化：把离屏源位图经 4×4 透视投影、近平面裁剪、双线性采样、边缘抗锯齿、
    /// <paramref name="clip"/>、<paramref name="opacity"/> 与 <paramref name="blendMode"/> 合成到目标位图。
    /// </summary>
    public static unsafe void Rasterize(
        Bitmap source,
        int sourceOffsetX,
        int sourceOffsetY,
        Rect localRect,
        float layerScale,
        in Matrix4x4 transform,
        in Matrix3x2 outerCtm,
        bool backfaceHidden,
        bool antiAlias,
        float opacity,
        BlendMode blendMode,
        Bitmap destination,
        int dstOffsetX,
        int dstOffsetY,
        ClipState clip,
        out PixelRect writtenBounds,
        out long workPixels)
    {
        writtenBounds = default;
        workPixels = 0;

        if (clip.IsEmpty || source.Width <= 0 || source.Height <= 0) return;
        if (opacity <= 0f && blendMode == BlendMode.SrcOver) return;
        opacity = Math.Clamp(opacity, 0f, 1f);

        Span<ClipVertex> clipped = stackalloc ClipVertex[6];
        int count = ProjectAndClip(localRect, sourceOffsetX, sourceOffsetY, layerScale, in transform, in outerCtm,
            backfaceHidden, clipped, out var screenBounds, out bool frontFacing);
        if (count < 3) return;

        var area = screenBounds.Intersect(clip.Bounds);
        if (area.IsEmpty) return;

        // 构造「源纹素 (u, v, 1) -> 齐次设备坐标 (px, py, pw)」的 3×3 单应矩阵并在 double 精度下求逆，
        // 得到精确的全局仿射透视校正插值式：(u/w, v/w, 1/w) = H⁻¹ · (x, y, 1)。
        var m = CombineTransform(in transform, in outerCtm);
        double invScale = 1.0 / layerScale;
        double ox = sourceOffsetX * invScale;
        double oy = sourceOffsetY * invScale;

        double h11 = m.M11 * invScale, h12 = m.M21 * invScale, h13 = ox * m.M11 + oy * m.M21 + m.M41;
        double h21 = m.M12 * invScale, h22 = m.M22 * invScale, h23 = ox * m.M12 + oy * m.M22 + m.M42;
        double h31 = m.M14 * invScale, h32 = m.M24 * invScale, h33 = ox * m.M14 + oy * m.M24 + m.M44;

        if (!TryInvert3x3(h11, h12, h13, h21, h22, h23, h31, h32, h33,
            out double i11, out double i12, out double i13,
            out double i21, out double i22, out double i23,
            out double i31, out double i32, out double i33))
            return;

        // 构造按顺时针排列的 2D 屏幕凸多边形（背面可见时反转顶点序以统一内法线方向）
        Span<double> polyX = stackalloc double[6];
        Span<double> polyY = stackalloc double[6];
        if (frontFacing)
        {
            for (int i = 0; i < count; i++)
            {
                double invW = 1.0 / clipped[i].W;
                polyX[i] = clipped[i].Px * invW;
                polyY[i] = clipped[i].Py * invW;
            }
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                var v = clipped[count - 1 - i];
                double invW = 1.0 / v.W;
                polyX[i] = v.Px * invW;
                polyY[i] = v.Py * invW;
            }
        }

        // 每条边的单位内法线方程：dist(x, y) = nx * x + ny * y + c >= 0 在多边形内部
        Span<double> edgeNx = stackalloc double[6];
        Span<double> edgeNy = stackalloc double[6];
        Span<double> edgeC = stackalloc double[6];
        int edgeCount = 0;
        for (int i = 0; i < count; i++)
        {
            int j = i + 1 == count ? 0 : i + 1;
            double dx = polyX[j] - polyX[i];
            double dy = polyY[j] - polyY[i];
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (!(len > 1e-9)) continue;
            double invLen = 1.0 / len;
            double nx = -dy * invLen;
            double ny = dx * invLen;
            edgeNx[edgeCount] = nx;
            edgeNy[edgeCount] = ny;
            edgeC[edgeCount] = -(nx * polyX[i] + ny * polyY[i]);
            edgeCount++;
        }
        if (edgeCount < 3) return;

        // 验证多边形质心符号，确保 H⁻¹ · (x, y, 1) 的 W 分量在多边形内部为正
        double cx = 0, cy = 0;
        for (int i = 0; i < count; i++) { cx += polyX[i]; cy += polyY[i]; }
        cx /= count; cy /= count;
        double cw = i31 * cx + i32 * cy + i33;
        if (cw < 0.0)
        {
            i11 = -i11; i12 = -i12; i13 = -i13;
            i21 = -i21; i22 = -i22; i23 = -i23;
            i31 = -i31; i32 = -i32; i33 = -i33;
        }

        int maxSpan = area.Width;
        bool useFastSrcOver = blendMode == BlendMode.SrcOver;
        Vector4[]? colors = null;
        float[]? covs = null;

        byte* srcBase = (byte*)source.Address;
        int srcRowBytes = source.RowBytes;
        int srcMaxX = source.Width - 1;
        int srcMaxY = source.Height - 1;
        bool srcBgra = source.Format == PixelFormat.Bgra8888;
        bool dstBgra = destination.Format == PixelFormat.Bgra8888;
        bool swapRB = srcBgra != dstBgra;
        double edgeMargin = antiAlias ? 0.5 : 0.0;
        const float Inv255 = 1f / 255f;
        uint opacity255 = (uint)(opacity * 255f + 0.5f);

        int minWrittenX = int.MaxValue, minWrittenY = int.MaxValue;
        int maxWrittenX = int.MinValue, maxWrittenY = int.MinValue;
        Span<double> edgeDists = stackalloc double[6];

        try
        {
            for (int y = area.Y; y < area.Bottom; y++)
            {
                double py = y + 0.5;
                double xLo = area.X;
                double xHi = area.Right;
                double xInnerLo = area.X;
                double xInnerHi = area.Right;
                bool hasInterior = true;
                bool skipRow = false;

                for (int e = 0; e < edgeCount; e++)
                {
                    double nx = edgeNx[e];
                    double baseVal = edgeNy[e] * py + edgeC[e];
                    double val = baseVal + edgeMargin;
                    if (nx > 1e-9)
                    {
                        double bound = -val / nx - 0.5;
                        if (bound > xLo) xLo = bound;
                        if (antiAlias)
                        {
                            double innerBound = -(baseVal - 0.5) / nx - 0.5;
                            if (innerBound > xInnerLo) xInnerLo = innerBound;
                        }
                        else if (bound > xInnerLo) xInnerLo = bound;
                    }
                    else if (nx < -1e-9)
                    {
                        double bound = -val / nx - 0.5;
                        if (bound < xHi) xHi = bound;
                        if (antiAlias)
                        {
                            double innerBound = -(baseVal - 0.5) / nx - 0.5;
                            if (innerBound < xInnerHi) xInnerHi = innerBound;
                        }
                        else if (bound < xInnerHi) xInnerHi = bound;
                    }
                    else
                    {
                        if (val < 0.0)
                        {
                            skipRow = true;
                            break;
                        }
                        if (antiAlias && baseVal < 0.5)
                            hasInterior = false;
                    }
                }
                if (skipRow) continue;

                int xStart = Math.Max(area.X, (int)Math.Floor(xLo));
                int xEnd = Math.Min(area.Right, (int)Math.Ceiling(xHi) + 1);
                if (xEnd <= xStart) continue;

                int innerStart = hasInterior ? Math.Clamp((int)Math.Ceiling(xInnerLo) + 1, xStart, xEnd) : xEnd;
                int innerEnd = hasInterior ? Math.Clamp((int)Math.Floor(xInnerHi), innerStart, xEnd) : xEnd;

                if (useFastSrcOver && !clip.HasMaskAt(y))
                {
                    int rowSpan = xEnd - xStart;
                    var dstRow = destination.GetRow(y - dstOffsetY);
                    fixed (byte* dstRowPtr = dstRow)
                    {
                        uint* dst = (uint*)dstRowPtr + (xStart - dstOffsetX);
                        double px0 = xStart + 0.5;
                        double curU = i11 * px0 + i12 * py + i13;
                        double curV = i21 * px0 + i22 * py + i23;
                        double curW = i31 * px0 + i32 * py + i33;

                        int leftEnd = innerStart;
                        if (leftEnd > xStart)
                        {
                            for (int e = 0; e < edgeCount; e++)
                                edgeDists[e] = edgeNx[e] * px0 + edgeNy[e] * py + edgeC[e];
                            RasterizeEdgeFastSrcOver(
                                xStart, leftEnd, xStart, dst,
                                ref curU, ref curV, ref curW, i11, i21, i31,
                                edgeNx, edgeDists, edgeCount, antiAlias, opacity,
                                srcBase, srcRowBytes, srcMaxX, srcMaxY, swapRB);
                        }

                        if (innerEnd > innerStart)
                        {
                            RasterizeInteriorFastSrcOver(
                                innerStart - xStart, innerEnd - xStart, dst,
                                ref curU, ref curV, ref curW, i11, i21, i31,
                                opacity255, srcBase, srcRowBytes, srcMaxX, srcMaxY, swapRB);
                        }

                        if (xEnd > innerEnd)
                        {
                            double pxR = innerEnd + 0.5;
                            for (int e = 0; e < edgeCount; e++)
                                edgeDists[e] = edgeNx[e] * pxR + edgeNy[e] * py + edgeC[e];
                            RasterizeEdgeFastSrcOver(
                                innerEnd, xEnd, xStart, dst,
                                ref curU, ref curV, ref curW, i11, i21, i31,
                                edgeNx, edgeDists, edgeCount, antiAlias, opacity,
                                srcBase, srcRowBytes, srcMaxX, srcMaxY, swapRB);
                        }
                    }

                    workPixels += rowSpan;
                    if (xStart < minWrittenX) minWrittenX = xStart;
                    if (xEnd > maxWrittenX) maxWrittenX = xEnd;
                    if (y < minWrittenY) minWrittenY = y;
                    if (y + 1 > maxWrittenY) maxWrittenY = y + 1;
                    continue;
                }

                colors ??= ArrayPool<Vector4>.Shared.Rent(maxSpan);
                covs ??= ArrayPool<float>.Shared.Rent(maxSpan);

                int spanLen = xEnd - xStart;
                double gpx0 = xStart + 0.5;
                double gCurU = i11 * gpx0 + i12 * py + i13;
                double gCurV = i21 * gpx0 + i22 * py + i23;
                double gCurW = i31 * gpx0 + i32 * py + i33;

                for (int e = 0; e < edgeCount; e++)
                    edgeDists[e] = edgeNx[e] * gpx0 + edgeNy[e] * py + edgeC[e];

                for (int i = 0; i < spanLen; i++)
                {
                    int gx = xStart + i;
                    float edgeCov = 1f;
                    if (gx < innerStart || gx >= innerEnd)
                    {
                        if (antiAlias)
                        {
                            for (int e = 0; e < edgeCount; e++)
                            {
                                double d = edgeDists[e] + 0.5;
                                if (d <= 0.0) { edgeCov = 0f; break; }
                                if (d < 1.0) edgeCov *= (float)d;
                            }
                        }
                        else
                        {
                            for (int e = 0; e < edgeCount; e++)
                            {
                                if (edgeDists[e] < 0.0) { edgeCov = 0f; break; }
                            }
                        }
                    }

                    float totalCov = edgeCov * opacity;
                    if (totalCov > 0f && gCurW > 1e-12)
                    {
                        double invW = 1.0 / gCurW;
                        float u = (float)(gCurU * invW);
                        float v = (float)(gCurV * invW);
                        colors[i] = SampleBilinear(srcBase, srcRowBytes, srcMaxX, srcMaxY, srcBgra, u, v, Inv255);
                        covs[i] = totalCov;
                    }
                    else
                    {
                        colors[i] = default;
                        covs[i] = 0f;
                    }

                    gCurU += i11;
                    gCurV += i21;
                    gCurW += i31;
                    for (int e = 0; e < edgeCount; e++) edgeDists[e] += edgeNx[e];
                }

                var covSpan = covs.AsSpan(0, spanLen);
                if (clip.HasMaskAt(y)) clip.Apply(y, xStart, covSpan);

                int first = 0, last = spanLen - 1;
                while (first <= last && covSpan[first] <= 0f) first++;
                while (last >= first && covSpan[last] <= 0f) last--;
                if (first > last) continue;

                int drawCount = last - first + 1;
                int drawX = xStart + first;
                var dstRowSlow = destination.GetRow(y - dstOffsetY).Slice((drawX - dstOffsetX) * 4, drawCount * 4);
                Blender.BlendRow(dstRowSlow, dstBgra, colors.AsSpan(first, drawCount), covSpan.Slice(first, drawCount), blendMode);

                workPixels += drawCount;
                if (drawX < minWrittenX) minWrittenX = drawX;
                if (drawX + drawCount > maxWrittenX) maxWrittenX = drawX + drawCount;
                if (y < minWrittenY) minWrittenY = y;
                if (y + 1 > maxWrittenY) maxWrittenY = y + 1;
            }
        }
        finally
        {
            if (colors is not null) ArrayPool<Vector4>.Shared.Return(colors);
            if (covs is not null) ArrayPool<float>.Shared.Return(covs);
        }

        GC.KeepAlive(source);
        if (maxWrittenX > minWrittenX && maxWrittenY > minWrittenY)
            writtenBounds = PixelRect.FromLTRB(minWrittenX, minWrittenY, maxWrittenX, maxWrittenY);
    }

    static unsafe void RasterizeEdgeFastSrcOver(
        int startX, int endX, int rowBaseX, uint* dstRow,
        ref double curU, ref double curV, ref double curW,
        double du, double dv, double dw,
        ReadOnlySpan<double> edgeNx, Span<double> edgeDists, int edgeCount,
        bool antiAlias, float opacity,
        byte* srcBase, int srcRowBytes, int srcMaxX, int srcMaxY, bool swapRB)
    {
        for (int x = startX; x < endX; x++)
        {
            float edgeCov = 1f;
            if (antiAlias)
            {
                for (int e = 0; e < edgeCount; e++)
                {
                    double d = edgeDists[e] + 0.5;
                    if (d <= 0.0) { edgeCov = 0f; break; }
                    if (d < 1.0) edgeCov *= (float)d;
                }
            }
            else
            {
                for (int e = 0; e < edgeCount; e++)
                {
                    if (edgeDists[e] < 0.0) { edgeCov = 0f; break; }
                }
            }

            if (edgeCov > 0f && curW > 1e-12)
            {
                uint cov255 = (uint)(edgeCov * opacity * 255f + 0.5f);
                if (cov255 > 0)
                {
                    double invW = 1.0 / curW;
                    uint px = SampleBilinearPacked(srcBase, srcRowBytes, srcMaxX, srcMaxY, srcMaxX, srcMaxY, (float)(curU * invW), (float)(curV * invW));
                    if (px != 0)
                    {
                        if (swapRB) px = SwapRB(px);
                        BlendSrcOverPacked(dstRow + (x - rowBaseX), px, cov255);
                    }
                }
            }

            curU += du;
            curV += dv;
            curW += dw;
            for (int e = 0; e < edgeCount; e++) edgeDists[e] += edgeNx[e];
        }
    }

    static unsafe void RasterizeInteriorFastSrcOver(
        int startIdx, int endIdx, uint* dstRow,
        ref double curURef, ref double curVRef, ref double curWRef,
        double du, double dv, double dw,
        uint opacity255,
        byte* srcBase, int srcRowBytes, int srcMaxX, int srcMaxY, bool swapRB)
    {
        const int SubStep = 16;
        double curU = curURef, curV = curVRef, curW = curWRef;
        float maxXF = srcMaxX, maxYF = srcMaxY;
        int idx = startIdx;
        while (idx < endIdx)
        {
            int rem = endIdx - idx;
            int step = rem >= SubStep ? SubStep : rem;
            double endW = curW + dw * step;

            // 自适应分段透视校正：跨段 w 变化平缓（<= 2%）时每 16 像素只做 1 次除法、段内线性步进（误差 < 0.04 纹素）；
            // 极端透视/近平面附近回退逐像素精确除法，兼顾极速与精度。
            if (step >= 4 && curW > 1e-12 && endW > 1e-12 && Math.Abs(endW - curW) <= 0.02 * Math.Min(curW, endW))
            {
                double invW0 = 1.0 / curW;
                double invW1 = 1.0 / endW;
                float u0 = (float)(curU * invW0);
                float v0 = (float)(curV * invW0);
                double nextU = curU + du * step;
                double nextV = curV + dv * step;
                float u1 = (float)(nextU * invW1);
                float v1 = (float)(nextV * invW1);
                float invStep = 1f / step;
                float stepU = (u1 - u0) * invStep;
                float stepV = (v1 - v0) * invStep;

                uint* dst = dstRow + idx;
                if (opacity255 == 255 && !swapRB)
                {
                    for (int k = 0; k < step; k++)
                    {
                        uint px = SampleBilinearPacked(srcBase, srcRowBytes, srcMaxX, srcMaxY, maxXF, maxYF, u0, v0);
                        if (px != 0)
                        {
                            uint sa = px >> 24;
                            if (sa == 255) dst[k] = px;
                            else dst[k] = SrcOverOpaqueCov(dst[k], px, sa);
                        }
                        u0 += stepU;
                        v0 += stepV;
                    }
                }
                else
                {
                    for (int k = 0; k < step; k++)
                    {
                        uint px = SampleBilinearPacked(srcBase, srcRowBytes, srcMaxX, srcMaxY, maxXF, maxYF, u0, v0);
                        if (px != 0)
                        {
                            if (swapRB) px = SwapRB(px);
                            BlendSrcOverPacked(dst + k, px, opacity255);
                        }
                        u0 += stepU;
                        v0 += stepV;
                    }
                }

                curU = nextU;
                curV = nextV;
                curW = endW;
                idx += step;
            }
            else
            {
                uint* dst = dstRow + idx;
                for (int k = 0; k < step; k++)
                {
                    if (curW > 1e-12)
                    {
                        double invW = 1.0 / curW;
                        uint px = SampleBilinearPacked(srcBase, srcRowBytes, srcMaxX, srcMaxY, maxXF, maxYF, (float)(curU * invW), (float)(curV * invW));
                        if (px != 0)
                        {
                            if (swapRB) px = SwapRB(px);
                            BlendSrcOverPacked(dst + k, px, opacity255);
                        }
                    }
                    curU += du;
                    curV += dv;
                    curW += dw;
                }
                idx += step;
            }
        }
        curURef = curU;
        curVRef = curV;
        curWRef = curW;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static unsafe uint SampleBilinearPacked(byte* basePtr, int rowBytes, int maxX, int maxY, float maxXF, float maxYF, float u, float v)
    {
        float fu = u - 0.5f;
        float fv = v - 0.5f;

        int xa, xb;
        uint tu;
        if (!(fu > 0f))
        {
            xa = xb = 0;
            tu = 0;
        }
        else if (fu >= maxXF)
        {
            xa = xb = maxX;
            tu = 0;
        }
        else
        {
            xa = (int)fu;
            xb = xa + 1;
            tu = (uint)((fu - xa) * 256f + 0.5f);
        }

        int ya, yb;
        uint tv;
        if (!(fv > 0f))
        {
            ya = yb = 0;
            tv = 0;
        }
        else if (fv >= maxYF)
        {
            ya = yb = maxY;
            tv = 0;
        }
        else
        {
            ya = (int)fv;
            yb = ya + 1;
            tv = (uint)((fv - ya) * 256f + 0.5f);
        }

        byte* rowA = basePtr + (long)ya * rowBytes;
        byte* rowB = ya == yb ? rowA : basePtr + (long)yb * rowBytes;
        uint c00 = *(uint*)(rowA + xa * 4);
        uint c10 = *(uint*)(rowA + xb * 4);
        uint c01 = *(uint*)(rowB + xa * 4);
        uint c11 = *(uint*)(rowB + xb * 4);

        // 全透明快速跳过 / 纯色区域零插值快路径（UI 卡片内部 >90% 命中）
        if ((c00 | c10 | c01 | c11) == 0) return 0;
        if (c00 == c10 && c00 == c01 && c00 == c11) return c00;

        uint invTu = 256u - tu;
        uint invTv = 256u - tv;

        uint rb0 = (((c00 & 0x00FF00FFu) * invTu + (c10 & 0x00FF00FFu) * tu + 0x00800080u) >> 8) & 0x00FF00FFu;
        uint ag0 = ((((c00 >> 8) & 0x00FF00FFu) * invTu + ((c10 >> 8) & 0x00FF00FFu) * tu + 0x00800080u) >> 8) & 0x00FF00FFu;
        uint rb1 = (((c01 & 0x00FF00FFu) * invTu + (c11 & 0x00FF00FFu) * tu + 0x00800080u) >> 8) & 0x00FF00FFu;
        uint ag1 = ((((c01 >> 8) & 0x00FF00FFu) * invTu + ((c11 >> 8) & 0x00FF00FFu) * tu + 0x00800080u) >> 8) & 0x00FF00FFu;

        uint rb = ((rb0 * invTv + rb1 * tv + 0x00800080u) >> 8) & 0x00FF00FFu;
        uint ag = ((ag0 * invTv + ag1 * tv + 0x00800080u) >> 8) & 0x00FF00FFu;
        return rb | (ag << 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint SwapRB(uint px) => (px & 0xFF00FF00u) | ((px & 0x00FF0000u) >> 16) | ((px & 0x000000FFu) << 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint Scale255(uint px, uint factor255)
    {
        uint rb = (px & 0x00FF00FFu) * factor255 + 0x00800080u;
        rb = ((rb + ((rb >> 8) & 0x00FF00FFu)) >> 8) & 0x00FF00FFu;
        uint ag = ((px >> 8) & 0x00FF00FFu) * factor255 + 0x00800080u;
        ag = ((ag + ((ag >> 8) & 0x00FF00FFu)) >> 8) & 0x00FF00FFu;
        return rb | (ag << 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint SrcOverOpaqueCov(uint dst, uint src, uint sa)
    {
        uint invA = 255u - sa;
        return src + Scale255(dst, invA);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static unsafe void BlendSrcOverPacked(uint* dstPtr, uint src, uint cov255)
    {
        if (cov255 < 255) src = Scale255(src, cov255);
        uint sa = src >> 24;
        if (sa == 0)
        {
            if (src == 0) return;
            *dstPtr = SrcOverOpaqueCov(*dstPtr, src, 0);
            return;
        }
        if (sa == 255)
        {
            *dstPtr = src;
            return;
        }
        *dstPtr = SrcOverOpaqueCov(*dstPtr, src, sa);
    }

    static unsafe Vector4 SampleBilinear(
        byte* basePtr, int rowBytes, int maxX, int maxY, bool bgra, float u, float v, float inv255)
    {
        float fu = u - 0.5f, fv = v - 0.5f;
        float iu = MathF.Floor(fu), iv = MathF.Floor(fv);
        float tu = fu - iu, tv = fv - iv;
        if (!(tu >= 0f && tu <= 1f)) tu = 0f;
        if (!(tv >= 0f && tv <= 1f)) tv = 0f;

        int xa = ClampTexel(iu, maxX), xb = ClampTexel(iu + 1f, maxX);
        int ya = ClampTexel(iv, maxY), yb = ClampTexel(iv + 1f, maxY);

        var c00 = ReadTexel(basePtr, rowBytes, xa, ya);
        var c10 = ReadTexel(basePtr, rowBytes, xb, ya);
        var c01 = ReadTexel(basePtr, rowBytes, xa, yb);
        var c11 = ReadTexel(basePtr, rowBytes, xb, yb);

        var top = c00 + (c10 - c00) * tu;
        var bottom = c01 + (c11 - c01) * tu;
        var c = (top + (bottom - top) * tv) * inv255;
        return bgra ? new Vector4(c.Z, c.Y, c.X, c.W) : c;
    }

    static int ClampTexel(float v, int max) => !(v > 0f) ? 0 : v >= max ? max : (int)v;

    static unsafe Vector4 ReadTexel(byte* basePtr, int rowBytes, int x, int y)
    {
        byte* p = basePtr + (long)y * rowBytes + x * 4;
        return new Vector4(p[0], p[1], p[2], p[3]);
    }

    static bool TryInvert3x3(
        double a11, double a12, double a13,
        double a21, double a22, double a23,
        double a31, double a32, double a33,
        out double i11, out double i12, out double i13,
        out double i21, out double i22, out double i23,
        out double i31, out double i32, out double i33)
    {
        double c11 = a22 * a33 - a23 * a32;
        double c12 = -(a21 * a33 - a23 * a31);
        double c13 = a21 * a32 - a22 * a31;

        double det = a11 * c11 + a12 * c12 + a13 * c13;
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-18)
        {
            i11 = i12 = i13 = i21 = i22 = i23 = i31 = i32 = i33 = 0;
            return false;
        }

        double invDet = 1.0 / det;
        i11 = c11 * invDet;
        i12 = -(a12 * a33 - a13 * a32) * invDet;
        i13 = (a12 * a23 - a13 * a22) * invDet;

        i21 = c12 * invDet;
        i22 = (a11 * a33 - a13 * a31) * invDet;
        i23 = -(a11 * a23 - a13 * a21) * invDet;

        i31 = c13 * invDet;
        i32 = -(a11 * a32 - a12 * a31) * invDet;
        i33 = (a11 * a22 - a12 * a21) * invDet;
        return true;
    }

    static int ClampToInt(double v)
    {
        const double Limit = 1 << 24;
        if (v <= -Limit) return -(1 << 24);
        if (v >= Limit) return 1 << 24;
        return (int)v;
    }
}
