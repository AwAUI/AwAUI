using System;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>接收一行覆盖率（0..1）。x 为该行第一个像素的设备坐标。</summary>
internal abstract class CoverageSink
{
    public abstract void Row(int y, int x, Span<float> coverage);

    float[] _runScratch = Array.Empty<float>();

    /// <summary>
    /// 一段覆盖率恒为 <paramref name="coverage"/>（&gt; 0）的像素（形状内部没有边经过的部分）。默认展开成一行再交给 <see cref="Row"/>；
    /// 能直接处理常量段的接收者（不透明纯色的全覆盖段直接填充）重写它，结果必须与展开后调用 <see cref="Row"/> 逐字节相同。
    /// </summary>
    public virtual void Run(int y, int x, int length, float coverage)
    {
        if (_runScratch.Length < length) _runScratch = new float[Math.Max(length, 64)];
        var row = new Span<float>(_runScratch, 0, length);
        row.Fill(coverage);
        Row(y, x, row);
    }
}

/// <summary>
/// 解析式抗锯齿的多边形光栅器：对每条边把有符号面积累积到单元格，再按行前缀求和得到覆盖率
/// （font-rs / tiny-skia 的思路）。结果与采样方式无关；支持非零与奇偶规则。
/// 按水平条带处理，内存占用与形状高度无关。
/// </summary>
internal sealed class Rasterizer
{
    const int BandHeight = 16;

    float[] _acc = Array.Empty<float>();
    float[] _row = Array.Empty<float>();
    int[] _rowMin = new int[BandHeight];
    int[] _rowMax = new int[BandHeight];
    int _stride;
    int _width;
    int _bandTop;
    // 每行被写入过的单元块（SparseBlock 个单元一位）：输出时据此区分有边经过的块与恒定的块，不必读取单元内容
    ulong[] _blocks = Array.Empty<ulong>();
    int _blockWords;

    /// <summary>
    /// 累计的工作量：每次填充加上 区域面积 + 点数 × 条带数（按条带扫描全部边、逐行累加）。调用方按帧清零，
    /// 用于每帧的工作量上限（见 <see cref="RasterContext.MaxWorkPerFrame"/>）。
    /// </summary>
    public long Work;

    /// <summary>在 <paramref name="clip"/> 内光栅化（窗口即裁剪区，见下面的重载）。</summary>
    public void Fill(PolyList poly, FillRule rule, bool antiAlias, PixelRect clip, CoverageSink sink) =>
        Fill(poly, rule, antiAlias, clip, clip, sink);

    /// <summary>
    /// 光栅化多边形，只把 <paramref name="clip"/> 内的覆盖率交给 <paramref name="sink"/>（每行一段，不超出 clip）。
    /// <para>
    /// 与裁剪无关：浮点累积的坐标系（列原点、在左右边界处切分边、条带的起点）只由「形状的设备包围盒 ∩ <paramref name="window"/>」决定，
    /// clip 只决定输出哪些行与列。所以只要 window 与几何相同，clip 内每个像素的覆盖率逐位相同，不论 clip 是整个目标还是一个损伤矩形
    /// （软件后端传整个根目标作为 window）。代价是每行要从窗口内形状的左边界开始累积（至多窗口宽度），而不是从 clip 的左边界开始。
    /// window 外的几何按贴边处理（对面积累积而言等价），所以 window 必须包含 clip 内像素依赖的全部几何（clip ⊆ window 即可）。
    /// </para>
    /// </summary>
    public void Fill(PolyList poly, FillRule rule, bool antiAlias, PixelRect clip, PixelRect window, CoverageSink sink)
    {
        if (!poly.TryGetBounds(out float l, out float t, out float r, out float b)) return;
        if (float.IsNaN(l) || float.IsNaN(r) || float.IsNaN(t) || float.IsNaN(b)) return;
        var win = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(window);
        var area = win.Intersect(clip);
        if (area.IsEmpty) return;

        // 输出列（相对 win.X）：只需算到 clip 的右边界，左侧必须从窗口内形状的左边界开始累积
        int outFrom = area.X - win.X, outTo = area.Right - win.X;
        // 条带对齐到 win.Y + 16k（与 clip 无关）
        int firstBand = win.Y + (area.Y - win.Y) / BandHeight * BandHeight;
        int bands = (area.Bottom - firstBand + BandHeight - 1) / BandHeight;
        Work += (long)outTo * (area.Bottom - firstBand) + (long)poly.PointCount * bands;
        _width = win.Width;
        _stride = _width + 2;
        EnsureBuffers(_stride * BandHeight, _width);
        _blockWords = (_stride + SparseBlock * 64 - 1) / (SparseBlock * 64);
        if (_blocks.Length < _blockWords * BandHeight) _blocks = new ulong[_blockWords * BandHeight];

        bool nonZero = rule == FillRule.NonZero;
        for (int bandTop = firstBand; bandTop < area.Bottom; bandTop += BandHeight)
        {
            int bandBottom = Math.Min(bandTop + BandHeight, win.Bottom);
            int rows = bandBottom - bandTop;
            _bandTop = bandTop;
            Array.Clear(_acc, 0, _stride * rows);
            for (int i = 0; i < rows; i++) { _rowMin[i] = int.MaxValue; _rowMax[i] = int.MinValue; }
            Array.Clear(_blocks, 0, _blockWords * rows);

            // 只处理与本条带相交的边
            for (int c = 0; c < poly.ContourCount; c++)
            {
                var contour = poly.Contour(c);
                int n = contour.Length;
                if (n < 2) continue;
                for (int i = 0; i < n; i++)
                {
                    var p0 = contour[i];
                    var p1 = contour[i + 1 == n ? 0 : i + 1];
                    if (Math.Max(p0.Y, p1.Y) <= bandTop || Math.Min(p0.Y, p1.Y) >= bandBottom) continue;
                    AddLine(p0.X - win.X, p0.Y, p1.X - win.X, p1.Y, bandTop, bandBottom);
                }
            }

            int rowFrom = Math.Max(bandTop, area.Y), rowTo = Math.Min(bandBottom, area.Bottom);
            for (int y = rowFrom; y < rowTo; y++)
            {
                int i = y - bandTop;
                if (_rowMin[i] > _rowMax[i]) continue;
                int from = Math.Max(0, _rowMin[i]);
                int to = Math.Min(Math.Min(_width, _rowMax[i] + 1), outTo);   // 最后一个被写入的单元之后累积值回到 0
                if (to <= outFrom || from >= to) continue;
                EmitRow(y, i, i * _stride, from, to, outFrom, win.X, nonZero, antiAlias, sink);
            }
        }
    }

    /// <summary>稀疏行的块大小：连续的全零块（没有边经过）组成常量段。是各 SIMD 档位分组宽度的倍数。</summary>
    const int SparseBlock = 16;

    /// <summary>
    /// 输出一行 [<paramref name="from"/>, <paramref name="to"/>) 的覆盖率（单元坐标，相对窗口），只输出 outFrom 之后的部分。
    /// 有边经过（写入过）的块照常前缀求和；没有写入过的连续块全为 0、覆盖率恒定（累积值加 0 不变），作为常量段交给
    /// <see cref="CoverageSink.Run"/>：覆盖率为 0 的段（镂空形状的内部）直接跳过，内部的实心段由接收者整段处理。
    /// 累积按单元顺序逐个相加，与一次处理整行完全相同，所以逐位一致。
    /// </summary>
    void EmitRow(int y, int row, int baseIdx, int from, int to, int outFrom, int originX, bool nonZero, bool antiAlias, CoverageSink sink)
    {
        float acc = 0;
        int x = from;
        int baseWord = row * _blockWords;
        while (x < to)
        {
            bool dense = Touched(baseWord, x / SparseBlock);
            // 延伸到第一个类别不同的块（块边界对齐到绝对单元下标）
            int end = Math.Min((x / SparseBlock + 1) * SparseBlock, to);
            while (end < to && Touched(baseWord, end / SparseBlock) == dense)
                end = Math.Min(end + SparseBlock, to);
            if (!dense)
            {
                // 没有写入过的块全为 0：累积值不变，覆盖率恒定
                float c = ScalarKernels.Coverage(acc, nonZero, antiAlias);
                int start = Math.Max(x, outFrom);
                if (c > 0 && start < end) sink.Run(y, originX + start, end - start, c);
            }
            else
            {
                var cells = new ReadOnlySpan<float>(_acc, baseIdx + x, end - x);
                if (end > outFrom)
                {
                    var buffer = new Span<float>(_row, 0, end - x);
                    if (Kernels.AccumulateCoverage(cells, acc, buffer, nonZero, antiAlias))
                    {
                        int start = Math.Max(x, outFrom);
                        sink.Row(y, originX + start, buffer.Slice(start - x));
                    }
                }
                // 段末的累积值（与内核相同的顺序逐个相加）接到下一段
                for (int k = 0; k < cells.Length; k++) acc += cells[k];
            }
            x = end;
        }
    }

    bool Touched(int baseWord, int block) => (_blocks[baseWord + (block >> 6)] & (1UL << (block & 63))) != 0;

    void EnsureBuffers(int accSize, int width)
    {
        if (_acc.Length < accSize) _acc = new float[accSize];
        if (_row.Length < width + 2) _row = new float[width + 2];
    }

    /// <summary>在 x = 0 与 x = width 处切分，区域外的部分贴到边界上（对面积累积而言等价）。</summary>
    void AddLine(float x0, float y0, float x1, float y1, int bandTop, int bandBottom)
    {
        if (y0 == y1) return;
        float w = _width;
        Span<float> ts = stackalloc float[4];
        int count = 0;
        ts[count++] = 0;
        if (x0 != x1)
        {
            float tA = (0 - x0) / (x1 - x0);
            float tB = (w - x0) / (x1 - x0);
            if (tA > 0 && tA < 1) ts[count++] = tA;
            if (tB > 0 && tB < 1) ts[count++] = tB;
        }
        ts[count++] = 1;
        if (count == 4 && ts[1] > ts[2]) (ts[1], ts[2]) = (ts[2], ts[1]);

        for (int i = 0; i + 1 < count; i++)
        {
            float ta = ts[i], tb = ts[i + 1];
            float ax = x0 + (x1 - x0) * ta, ay = y0 + (y1 - y0) * ta;
            float bx = x0 + (x1 - x0) * tb, by = y0 + (y1 - y0) * tb;
            if (i == 0) { ax = x0; ay = y0; }
            if (i + 1 == count - 1) { bx = x1; by = y1; }
            DrawLine(Clamp(ax, w), ay, Clamp(bx, w), by, bandTop, bandBottom);
        }
    }

    static float Clamp(float v, float max) => v < 0 ? 0 : v > max ? max : v;

    void DrawLine(float x0, float y0, float x1, float y1, int bandTop, int bandBottom)
    {
        if (y0 == y1) return;
        float dir = 1;
        if (y0 > y1)
        {
            (x0, x1) = (x1, x0);
            (y0, y1) = (y1, y0);
            dir = -1;
        }
        float ys = Math.Max(y0, bandTop), ye = Math.Min(y1, bandBottom);
        if (ys >= ye) return;

        float dxdy = (x1 - x0) / (y1 - y0);
        float x = x0 + (ys - y0) * dxdy;
        float maxX = _width;
        // 钳制到 [0, 宽度]，NaN 也落到 0：几乎水平的边 dxdy 可以是无穷大，ys == y0 时 0·∞ = NaN；
        // 正常输入的舍入也可能给出略小于 0 或略大于宽度的 x。两者都会让下面的单元下标越界。
        if (!(x >= 0)) x = 0; else if (x > maxX) x = maxX;
        int yStart = (int)MathF.Floor(ys);
        int yEnd = (int)MathF.Ceiling(ye);

        for (int y = yStart; y < yEnd; y++)
        {
            float top = Math.Max(y, ys);
            float bottom = Math.Min(y + 1, ye);
            float dy = bottom - top;
            if (dy <= 0) continue;
            float xnext = x + dxdy * dy;
            if (!(xnext >= 0)) xnext = 0; else if (xnext > maxX) xnext = maxX;
            float d = dy * dir;
            int ri = y - _bandTop;
            int line = ri * _stride;

            float xa = Math.Min(x, xnext), xb = Math.Max(x, xnext);
            float xaFloor = MathF.Floor(xa);
            int xai = (int)xaFloor;
            int xbi = (int)MathF.Ceiling(xb);

            if (xbi <= xai + 1)
            {
                // 整段落在一个像素列内：按梯形中点分配
                float xmf = 0.5f * (x + xnext) - xaFloor;
                _acc[line + xai] += d - d * xmf;
                _acc[line + xai + 1] += d * xmf;
                Touch(ri, xai, xai + 1);
            }
            else
            {
                float s = 1 / (xb - xa);
                float xaf = xa - xaFloor;
                float a0 = 0.5f * s * (1 - xaf) * (1 - xaf);
                float xbf = xb - xbi + 1;
                float am = 0.5f * s * xbf * xbf;
                _acc[line + xai] += d * a0;
                if (xbi == xai + 2)
                    _acc[line + xai + 1] += d * (1 - a0 - am);
                else
                {
                    float a1 = s * (1.5f - xaf);
                    _acc[line + xai + 1] += d * (a1 - a0);
                    for (int xi = xai + 2; xi < xbi - 1; xi++) _acc[line + xi] += d * s;
                    float a2 = a1 + (xbi - xai - 3) * s;
                    _acc[line + xbi - 1] += d * (1 - a2 - am);
                }
                _acc[line + xbi] += d * am;
                Touch(ri, xai, xbi);
            }
            x = xnext;
        }
    }

    void Touch(int row, int min, int max)
    {
        if (min < _rowMin[row]) _rowMin[row] = min;
        if (max > _rowMax[row]) _rowMax[row] = max;
        int baseWord = row * _blockWords;
        for (int blk = min / SparseBlock, last = max / SparseBlock; blk <= last; blk++)
            _blocks[baseWord + (blk >> 6)] |= 1UL << (blk & 63);
    }
}
