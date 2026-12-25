using System;
using System.Numerics;
using System.Runtime.CompilerServices;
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
internal sealed unsafe partial class Rasterizer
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
    // _acc 与 _blocks 在常规流程下保持“用完即稀疏清零”的零态不变式；仅当接收者抛异常中途退出时标记为脏，下次进入时做一次全清。
    bool _buffersDirty;

    // 多条带大路径的按条带分桶边缓存（按需增长并跨帧复用，将 O(E×B) 降为 O(E + B + Σ边跨条带数) 且保持严格轮廓序逐位一致）
    struct BandEdge
    {
        public float X0, Y0, X1, Y1;
        public int FirstBand, LastBand;
    }

    BandEdge[] _bandEdgeBuf = Array.Empty<BandEdge>();
    int[] _bandCounts = Array.Empty<int>();
    int[] _bandStarts = Array.Empty<int>();
    int[] _bandCursors = Array.Empty<int>();
    int[] _bandIndices = Array.Empty<int>();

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
    public void Fill(PolyList poly, FillRule rule, bool antiAlias, PixelRect clip, PixelRect window, CoverageSink sink,
        int column = 0, float[]? carry = null, EdgeIndex? index = null)
    {
        PixelRect win;
        if (index is not null) win = index.Window;
        else
        {
            if (!poly.TryGetBounds(out float l, out float t, out float r, out float b)) return;
            if (float.IsNaN(l) || float.IsNaN(r) || float.IsNaN(t) || float.IsNaN(b)) return;
            win = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(window);
        }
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
        if (_buffersDirty)
        {
            Array.Clear(_acc);
            Array.Clear(_blocks);
            _buffersDirty = false;
        }

        bool nonZero = rule == FillRule.NonZero;
        // 跨 ≥ 6 个条带（≥ 192 设备像素）且点数 ≥ 32 时按条带分桶（O(E + B) 两遍计数排序），
        // 保证每条带内边按原始轮廓序访问（与逐条带全扫逐位一致）；小形状直接顺序扫描避免分桶缓冲写入。
        // Long contours amortize the edge index even on a short dirty strip.
        bool useBinning = bands >= 6 && poly.PointCount >= 32 || bands >= 3 && poly.PointCount >= 512;
        if (useBinning && index is null)
        {
            int edgeCap = poly.PointCount;
            if (_bandEdgeBuf.Length < edgeCap) _bandEdgeBuf = new BandEdge[EdgeCapacity(edgeCap, 64)];
            if (_bandCounts.Length < bands)
            {
                int bCap = Math.Max(bands, 32);
                _bandCounts = new int[bCap];
                _bandStarts = new int[bCap + 1];
                _bandCursors = new int[bCap];
            }
            new Span<int>(_bandCounts, 0, bands).Clear();

            int edgeCount = 0;
            int totalSpans = 0;
            float areaBottomF = area.Bottom;
            float firstBandF = firstBand;
            float winXF = win.X;
            int lastBandIdx = bands - 1;

            for (int c = 0; c < poly.ContourCount; c++)
            {
                var contour = poly.Contour(c);
                int n = contour.Length;
                if (n < 2) continue;
                fixed (Vector2* pts = contour)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var p0 = pts[i];
                        var p1 = i + 1 < n ? pts[i + 1] : pts[0];
                        if (p0.Y == p1.Y) continue;
                        float minY = p0.Y < p1.Y ? p0.Y : p1.Y;
                        float maxY = p0.Y < p1.Y ? p1.Y : p0.Y;
                        if (!(maxY > firstBandF && minY < areaBottomF)) continue;
                        int b0 = minY <= firstBandF ? 0 : (int)((minY - firstBandF) * (1f / BandHeight));
                        if (b0 > lastBandIdx) continue;
                        // 严格复现 maxY > bandTop && minY < bandBottom 的边界判定（处理恰好落在条带边界上的浮点坐标）
                        int b1 = maxY >= areaBottomF ? lastBandIdx : (int)((maxY - firstBandF) * (1f / BandHeight));
                        if (b1 > lastBandIdx) b1 = lastBandIdx;
                        while (b0 > 0 && minY < firstBand + b0 * BandHeight) b0--;
                        while (b0 <= b1 && !(maxY > firstBand + b0 * BandHeight && minY < Math.Min(firstBand + (b0 + 1) * BandHeight, win.Bottom))) b0++;
                        while (b1 >= b0 && !(maxY > firstBand + b1 * BandHeight && minY < Math.Min(firstBand + (b1 + 1) * BandHeight, win.Bottom))) b1--;
                        if (b0 > b1) continue;

                        _bandEdgeBuf[edgeCount++] = new BandEdge
                        {
                            X0 = p0.X - winXF,
                            Y0 = p0.Y,
                            X1 = p1.X - winXF,
                            Y1 = p1.Y,
                            FirstBand = b0,
                            LastBand = b1,
                        };
                        for (int bIdx = b0; bIdx <= b1; bIdx++) _bandCounts[bIdx]++;
                        totalSpans += b1 - b0 + 1;
                    }
                }
            }

            if (edgeCount == 0) return;

            int offset = 0;
            for (int bIdx = 0; bIdx < bands; bIdx++)
            {
                _bandStarts[bIdx] = offset;
                _bandCursors[bIdx] = offset;
                offset += _bandCounts[bIdx];
            }
            _bandStarts[bands] = offset;

            // For a union of many small contours, the number of references
            // varies with the band picked up by this worker. Use the full
            // geometry as a bounded floor, independent of that first band.
            if (_bandIndices.Length < totalSpans)
            {
                int reserve = poly.ContourCount >= 128 ? Math.Min(edgeCap, 16384) : 0;
                // A worker can take a denser strip next frame. For a long
                // contour, keep room for at least one index per input edge.
                int minimum = Math.Min(edgeCap, 8192);
                _bandIndices = new int[Math.Max(Math.Max(reserve, minimum), EdgeCapacity(totalSpans, 128))];
            }
            fixed (BandEdge* edgePtr = _bandEdgeBuf)
            fixed (int* cursorsPtr = _bandCursors)
            fixed (int* indicesPtr = _bandIndices)
            {
                for (int e = 0; e < edgeCount; e++)
                {
                    int b0 = edgePtr[e].FirstBand, b1 = edgePtr[e].LastBand;
                    for (int bIdx = b0; bIdx <= b1; bIdx++)
                        indicesPtr[cursorsPtr[bIdx]++] = e;
                }
            }

            fixed (float* accPtr = _acc, rowPtr = _row)
            fixed (int* rowMinPtr = _rowMin, rowMaxPtr = _rowMax)
            fixed (ulong* blocksPtr = _blocks)
            fixed (BandEdge* edgePtr = _bandEdgeBuf)
            fixed (int* indicesPtr = _bandIndices)
            {
                for (int bIdx = 0; bIdx < bands; bIdx++)
                {
                    int eStart = _bandStarts[bIdx], eEnd = _bandStarts[bIdx + 1];
                    if (eStart == eEnd) continue;
                    int bandTop = firstBand + bIdx * BandHeight;
                    int bandBottom = Math.Min(bandTop + BandHeight, win.Bottom);
                    int rows = bandBottom - bandTop;
                    _bandTop = bandTop;
                    for (int i = 0; i < rows; i++) { rowMinPtr[i] = int.MaxValue; rowMaxPtr[i] = int.MinValue; }
                    _buffersDirty = true;

                    for (int k = eStart; k < eEnd; k++)
                    {
                        BandEdge* e = edgePtr + indicesPtr[k];
                        AddLine<SparseRows>(e->X0, e->Y0, e->X1, e->Y1, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, blocksPtr);
                    }

                    int rowFrom = Math.Max(bandTop, area.Y), rowTo = Math.Min(bandBottom, area.Bottom);
                    for (int y = rowFrom; y < rowTo; y++)
                    {
                        int i = y - bandTop;
                        int rMin = rowMinPtr[i], rMax = rowMaxPtr[i];
                        if (rMin > rMax) continue;
                        int from = Math.Max(0, rMin);
                        int to = Math.Min(Math.Min(_width, rMax + 1), outTo);
                        if (to <= outFrom || from >= to) continue;
                        EmitRow(y, i, i * _stride, from, to, outFrom, win.X, nonZero, antiAlias, sink, accPtr, rowPtr, blocksPtr, column - win.X, carry);
                    }
                    ClearTouchedSparse(rows, accPtr, blocksPtr, rowMinPtr, rowMaxPtr);
                    _buffersDirty = false;
                }
            }
            return;
        }

        fixed (float* accPtr = _acc, rowPtr = _row)
        fixed (int* rowMinPtr = _rowMin, rowMaxPtr = _rowMax)
        fixed (ulong* blocksPtr = _blocks)
        {
            for (int bandTop = firstBand; bandTop < area.Bottom; bandTop += BandHeight)
            {
                int bandBottom = Math.Min(bandTop + BandHeight, win.Bottom);
                int rows = bandBottom - bandTop;
                _bandTop = bandTop;
                for (int i = 0; i < rows; i++) { rowMinPtr[i] = int.MaxValue; rowMaxPtr[i] = int.MinValue; }
                _buffersDirty = true;

                if (index is not null)
                    AddIndexedEdges(index, poly.Points, win.X, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, blocksPtr);
                else
                {
                    for (int c = 0; c < poly.ContourCount; c++)
                    {
                        var contour = poly.Contour(c);
                        int n = contour.Length;
                        if (n < 2) continue;
                        fixed (Vector2* pts = contour)
                        {
                            for (int i = 0; i < n; i++)
                            {
                                var p0 = pts[i];
                                var p1 = i + 1 < n ? pts[i + 1] : pts[0];
                                if (Math.Max(p0.Y, p1.Y) > bandTop && Math.Min(p0.Y, p1.Y) < bandBottom)
                                    AddLine<SparseRows>(p0.X - win.X, p0.Y, p1.X - win.X, p1.Y, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, blocksPtr);
                            }
                        }
                    }
                }

                int rowFrom = Math.Max(bandTop, area.Y), rowTo = Math.Min(bandBottom, area.Bottom);
                for (int y = rowFrom; y < rowTo; y++)
                {
                    int i = y - bandTop;
                    int rMin = rowMinPtr[i], rMax = rowMaxPtr[i];
                    if (rMin > rMax) continue;
                    int from = Math.Max(0, rMin);
                    int to = Math.Min(Math.Min(_width, rMax + 1), outTo);   // 最后一个被写入的单元之后累积值回到 0
                    if (to <= outFrom || from >= to) continue;
                    EmitRow(y, i, i * _stride, from, to, outFrom, win.X, nonZero, antiAlias, sink, accPtr, rowPtr, blocksPtr, column - win.X, carry);
                }
                ClearTouchedSparse(rows, accPtr, blocksPtr, rowMinPtr, rowMaxPtr);
                _buffersDirty = false;
            }
        }
    }

    /// <summary>
    /// 与 <see cref="Fill(PolyList, FillRule, bool, PixelRect, PixelRect, CoverageSink, int, float[], EdgeIndex)"/>
    /// 配合 <c>MaskSink.Reset(mask, maskRect, null, offset)</c> 逐位相同，供小遮罩缓存未命中时使用。
    /// 目标区域必须已清零：只在某行存在正覆盖率时写入 [起点, 终点) 的值，其余单元保持 0。
    /// <para>
    /// 区别只在簿记：不维护稀疏块位图、不经虚调用的接收者和中间行缓冲。条带划分、边的访问顺序和
    /// 每个单元的加法顺序都与通用路径相同；<see cref="Kernels.AccumulateCoverage"/> 严格按单元顺序累加，
    /// 所以把通用路径按块切开的若干段合成一次调用不改变任何结果。
    /// </para>
    /// </summary>
    public void FillMask(PolyList poly, FillRule rule, bool antiAlias, PixelRect clip, PixelRect window,
        float[] mask, PixelRect maskRect, int offset = 0)
    {
        if (!poly.TryGetBounds(out float l, out float t, out float r, out float b)) return;
        if (float.IsNaN(l) || float.IsNaN(r) || float.IsNaN(t) || float.IsNaN(b)) return;
        var win = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(window);
        var area = win.Intersect(clip);
        if (area.IsEmpty) return;

        int outFrom = area.X - win.X, outTo = area.Right - win.X;
        int firstBand = win.Y + (area.Y - win.Y) / BandHeight * BandHeight;
        int bands = (area.Bottom - firstBand + BandHeight - 1) / BandHeight;
        Work += (long)outTo * (area.Bottom - firstBand) + (long)poly.PointCount * bands;
        _width = win.Width;
        _stride = _width + 2;
        EnsureBuffers(_stride * BandHeight, _width);
        if (_buffersDirty)
        {
            Array.Clear(_acc);
            if (_blocks.Length > 0) Array.Clear(_blocks);
            _buffersDirty = false;
        }
        bool nonZero = rule == FillRule.NonZero;
        int maskWidth = maskRect.Width;

        fixed (float* accPtr = _acc, rowPtr = _row)
        fixed (int* rowMinPtr = _rowMin, rowMaxPtr = _rowMax)
        {
            for (int bandTop = firstBand; bandTop < area.Bottom; bandTop += BandHeight)
            {
                int bandBottom = Math.Min(bandTop + BandHeight, win.Bottom);
                int rows = bandBottom - bandTop;
                _bandTop = bandTop;
                for (int i = 0; i < rows; i++) { rowMinPtr[i] = int.MaxValue; rowMaxPtr[i] = int.MinValue; }
                _buffersDirty = true;

                for (int c = 0; c < poly.ContourCount; c++)
                {
                    var contour = poly.Contour(c);
                    int n = contour.Length;
                    if (n < 2) continue;
                    fixed (Vector2* pts = contour)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            var p0 = pts[i];
                            var p1 = i + 1 < n ? pts[i + 1] : pts[0];
                            if (Math.Max(p0.Y, p1.Y) > bandTop && Math.Min(p0.Y, p1.Y) < bandBottom)
                                AddLine<DenseRows>(p0.X - win.X, p0.Y, p1.X - win.X, p1.Y, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, null);
                        }
                    }
                }

                int rowFrom = Math.Max(bandTop, area.Y), rowTo = Math.Min(bandBottom, area.Bottom);
                for (int y = rowFrom; y < rowTo; y++)
                {
                    int i = y - bandTop;
                    int rMin = rowMinPtr[i], rMax = rowMaxPtr[i];
                    if (rMin > rMax) continue;
                    int from = Math.Max(0, rMin);
                    int to = Math.Min(Math.Min(_width, rMax + 1), outTo);
                    if (to <= outFrom || from >= to) continue;
                    float acc = 0;
                    var row = new Span<float>(rowPtr, to - from);
                    if (!Kernels.AccumulateCoverage(new ReadOnlySpan<float>(accPtr + i * _stride + from, to - from), ref acc, row, nonZero, antiAlias))
                        continue;
                    int start = Math.Max(from, outFrom);
                    row.Slice(start - from).CopyTo(mask.AsSpan(offset + (y - maskRect.Y) * maskWidth + (win.X + start - maskRect.X), to - start));
                }
                for (int i = 0; i < rows; i++)
                {
                    int rMin = rowMinPtr[i], rMax = rowMaxPtr[i];
                    if (rMin > rMax) continue;
                    new Span<float>(accPtr + i * _stride + rMin, rMax - rMin + 1).Clear();
                }
                _buffersDirty = false;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    void ClearTouchedSparse(int rows, float* accPtr, ulong* blocksPtr, int* rowMinPtr, int* rowMaxPtr)
    {
        int stride = _stride;
        int blockWords = _blockWords;
        for (int i = 0; i < rows; i++)
        {
            int rMin = rowMinPtr[i], rMax = rowMaxPtr[i];
            if (rMin > rMax) continue;
            new Span<float>(accPtr + i * stride + rMin, rMax - rMin + 1).Clear();
            int w0 = rMin >> 10, w1 = rMax >> 10;
            ulong* rowBlocks = blocksPtr + i * blockWords;
            for (int w = w0; w <= w1; w++) rowBlocks[w] = 0;
        }
    }

    /// <summary>边写入单元时如何记录行的有效范围；按结构体特化，JIT 为每种策略各生成一份 DrawLine。</summary>
    internal interface IRowTracking
    {
        /// <summary>是否同时维护稀疏块位图（<see cref="EmitRow"/> 用它区分有边经过的块与恒定块）。</summary>
        static abstract bool Sparse { get; }
    }

    internal readonly struct SparseRows : IRowTracking
    {
        public static bool Sparse => true;
    }

    internal readonly struct DenseRows : IRowTracking
    {
        public static bool Sparse => false;
    }

    /// <summary>稀疏行的块大小：连续的全零块（没有边经过）组成常量段。是各 SIMD 档位分组宽度的倍数。</summary>
    const int SparseBlock = 16;

    /// <summary>
    /// 输出一行 [<paramref name="from"/>, <paramref name="to"/>) 的覆盖率（单元坐标，相对窗口），只输出 outFrom 之后的部分。
    /// 有边经过（写入过）的块照常前缀求和；没有写入过的连续块全为 0、覆盖率恒定（累积值加 0 不变），作为常量段交给
    /// <see cref="CoverageSink.Run"/>：覆盖率为 0 的段（镂空形状的内部）直接跳过，内部的实心段由接收者整段处理。
    /// 累积按单元顺序逐个相加，与一次处理整行完全相同，所以逐位一致。
    /// </summary>
    void EmitRow(int y, int row, int baseIdx, int from, int to, int outFrom, int originX, bool nonZero, bool antiAlias, CoverageSink sink,
        float* accPtr, float* rowPtr, ulong* blocksPtr, int column, float[]? carry)
    {
        float acc = 0;
        int x = from;
        ulong* rowBlocks = blocksPtr + row * _blockWords;
        while (x < to)
        {
            bool dense = Touched(rowBlocks, x >> 4);
            // 延伸到第一个类别不同的块（块边界对齐到绝对单元下标，SparseBlock = 16）
            int end = Math.Min(((x >> 4) + 1) << 4, to);
            while (end < to && Touched(rowBlocks, end >> 4) == dense)
                end = Math.Min(end + SparseBlock, to);
            // On a warm-up replay the checkpoint can fall inside a run. Keep
            // the normal SIMD run intact and sum only its prefix, in cell order.
            if (column > x && column < end && carry is not null)
            {
                float prefix = acc;
                if (dense)
                    for (int k = x; k < column; k++) prefix += accPtr[baseIdx + k];
                carry[y] = prefix;
            }
            if (!dense)
            {
                // 没有写入过的块全为 0：累积值不变，覆盖率恒定
                float c = ScalarKernels.Coverage(acc, nonZero, antiAlias);
                int start = Math.Max(x, outFrom);
                if (c > 0 && start < end) sink.Run(y, originX + start, end - start, c);
            }
            else
            {
                int len = end - x;
                float* cellBase = accPtr + baseIdx + x;
                if (end > outFrom)
                {
                    var cells = new ReadOnlySpan<float>(cellBase, len);
                    var buffer = new Span<float>(rowPtr, len);
                    if (Kernels.AccumulateCoverage(cells, ref acc, buffer, nonZero, antiAlias))
                    {
                        int start = Math.Max(x, outFrom);
                        sink.Row(y, originX + start, buffer.Slice(start - x));
                    }
                }
                else
                {
                    // 裁剪左边界之前的段只需推进累积值，无需计算覆盖率
                    for (int k = 0; k < len; k++) acc += cellBase[k];
                }
            }
            if (column == end && carry is not null) carry[y] = acc;
            x = end;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool Touched(ulong* rowBlocks, int block) => (rowBlocks[block >> 6] & (1UL << (block & 63))) != 0;

    // Small animated changes frequently add just one edge or bin entry. Leave
    // headroom for the next sample, bounded even for exceptionally large paths.
    static int EdgeCapacity(int required, int minimum) =>
        Math.Max(minimum, required + Math.Min(required >> 2, Math.Min(4096, Array.MaxLength - required)));

    // Grid strokes use the full shape window even when clipped to a narrow
    // column. A helper may see its first job long after the target warmed up.
    internal void ReserveGridWidth(int width)
    {
        EnsureBuffers((width + 2) * BandHeight, width);
        int words = ((width + 2) + SparseBlock * 64 - 1) / (SparseBlock * 64);
        if (_blocks.Length < words * BandHeight) _blocks = new ulong[words * BandHeight];
    }

    void EnsureBuffers(int accSize, int width)
    {
        if (_acc.Length < accSize) _acc = new float[accSize];
        if (_row.Length < width + 2) _row = new float[width + 2];
    }

    /// <summary>在 x = 0 与 x = width 处切分，区域外的部分贴到边界上（对面积累积而言等价）。</summary>
    void AddLine<TRows>(float x0, float y0, float x1, float y1, int bandTop, int bandBottom,
        float* accPtr, int* rowMinPtr, int* rowMaxPtr, ulong* blocksPtr) where TRows : struct, IRowTracking
    {
        if (y0 == y1) return;
        float w = _width;
        // 绝大部分多边形边完全落在 [0, width] 内：零除法、零 stackalloc 直接光栅化
        if (x0 >= 0 && x0 <= w && x1 >= 0 && x1 <= w)
        {
            DrawLine<TRows>(x0, y0, x1, y1, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, blocksPtr);
            return;
        }
        float* ts = stackalloc float[4];
        int count = 0;
        ts[count++] = 0;
        if (x0 != x1)
        {
            float dx = x1 - x0;
            float tA = (0 - x0) / dx;
            float tB = (w - x0) / dx;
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
            DrawLine<TRows>(Clamp(ax, w), ay, Clamp(bx, w), by, bandTop, bandBottom, accPtr, rowMinPtr, rowMaxPtr, blocksPtr);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Clamp(float v, float max) => v < 0 ? 0 : v > max ? max : v;

    void DrawLine<TRows>(float x0, float y0, float x1, float y1, int bandTop, int bandBottom,
        float* accPtr, int* rowMinPtr, int* rowMaxPtr, ulong* blocksPtr) where TRows : struct, IRowTracking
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
        if (!(x >= 0)) x = 0; else if (x > maxX) x = maxX;
        int yStart = (int)MathF.Floor(ys);
        int yEnd = (int)MathF.Ceiling(ye);
        int stride = _stride;
        int blockWords = _blockWords;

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
            float* linePtr = accPtr + ri * stride;

            float xa = Math.Min(x, xnext), xb = Math.Max(x, xnext);
            float xaFloor = MathF.Floor(xa);
            int xai = (int)xaFloor;
            int xbi = (int)MathF.Ceiling(xb);

            if (xbi <= xai + 1)
            {
                // 整段落在一个像素列内：按梯形中点分配
                float xmf = 0.5f * (x + xnext) - xaFloor;
                linePtr[xai] += d - d * xmf;
                linePtr[xai + 1] += d * xmf;
                Touch<TRows>(ri, xai, xai + 1, blockWords, rowMinPtr, rowMaxPtr, blocksPtr);
            }
            else
            {
                float s = 1 / (xb - xa);
                float xaf = xa - xaFloor;
                float a0 = 0.5f * s * (1 - xaf) * (1 - xaf);
                float xbf = xb - xbi + 1;
                float am = 0.5f * s * xbf * xbf;
                linePtr[xai] += d * a0;
                if (xbi == xai + 2)
                    linePtr[xai + 1] += d * (1 - a0 - am);
                else
                {
                    float a1 = s * (1.5f - xaf);
                    linePtr[xai + 1] += d * (a1 - a0);
                    float ds = d * s;
                    float* mid = linePtr + xai + 2;
                    int midCount = xbi - 1 - (xai + 2);
                    for (int k = 0; k < midCount; k++) mid[k] += ds;
                    float a2 = a1 + (xbi - xai - 3) * s;
                    linePtr[xbi - 1] += d * (1 - a2 - am);
                }
                linePtr[xbi] += d * am;
                Touch<TRows>(ri, xai, xbi, blockWords, rowMinPtr, rowMaxPtr, blocksPtr);
            }
            x = xnext;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Touch<TRows>(int row, int min, int max, int blockWords, int* rowMinPtr, int* rowMaxPtr, ulong* blocksPtr)
        where TRows : struct, IRowTracking
    {
        if (min < rowMinPtr[row]) rowMinPtr[row] = min;
        if (max > rowMaxPtr[row]) rowMaxPtr[row] = max;
        // Specialized per struct: the dense variant never reads or writes the block bitmap.
        if (!TRows.Sparse) return;
        ulong* rowBlocks = blocksPtr + row * blockWords;
        int firstBlk = min >> 4, lastBlk = max >> 4;
        int w0 = firstBlk >> 6, w1 = lastBlk >> 6;
        ulong startMask = ~0UL << (firstBlk & 63);
        ulong endMask = ~0UL >> (63 - (lastBlk & 63));
        if (w0 == w1)
        {
            rowBlocks[w0] |= startMask & endMask;
        }
        else
        {
            rowBlocks[w0] |= startMask;
            for (int w = w0 + 1; w < w1; w++) rowBlocks[w] = ~0UL;
            rowBlocks[w1] |= endMask;
        }
    }
}
