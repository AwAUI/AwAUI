using System;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 水平方向行程压缩的圆角条带：保存左右圆角覆盖率，平直中段每行只记单个常量值 <see cref="Mid"/>；
/// 中段宽度不足 16 像素时（小按钮、圆形）直接存整行 <see cref="Full"/>。
/// 宽卡片（如 1344×21）可从 ~113 KB 压缩到 ~4 KB，且与未压缩数组逐位等价。
/// </summary>
internal sealed class RoundStrip
{
    public readonly int Width;
    public readonly int Rows;
    public readonly float[]? Full;
    public readonly float[]? Left;
    public readonly float[]? Right;
    public readonly float[]? Mid;
    public readonly int LeftW;
    public readonly int RightX;
    public readonly int RightW;

    RoundStrip(int width, int rows, float[]? full, float[]? left, float[]? right, float[]? mid, int leftW, int rightX)
    {
        Width = width;
        Rows = rows;
        Full = full;
        Left = left;
        Right = right;
        Mid = mid;
        LeftW = leftW;
        RightX = rightX;
        RightW = width - rightX;
    }

    public int Floats => (Full?.Length ?? 0) + (Left?.Length ?? 0) + (Right?.Length ?? 0) + (Mid?.Length ?? 0);

    public static RoundStrip Compress(ReadOnlySpan<float> data, int width, int rows)
        => CompressFill(data, width, rows, null);

    // 只允许复用前一帧已归还的填充条带，普通裁剪遮罩从不借用这些数组。
    internal static RoundStrip CompressFill(ReadOnlySpan<float> data, int width, int rows, RoundStrip? returned)
    {
        static float[] Fit(float[]? previous, int count) => previous is not null && previous.Length >= count
            ? previous : new float[count];
        int leftW = 0, rightX = width;
        if (width >= 16)
        {
            int midCol = width >> 1;
            for (int r = 0; r < rows; r++)
            {
                var row = data.Slice(r * width, width);
                float mv = row[midCol];
                int l = midCol;
                while (l > leftW && row[l - 1] == mv) l--;
                if (l > leftW) leftW = l;
                int ri = midCol + 1;
                while (ri < rightX && row[ri] == mv) ri++;
                if (ri < rightX) rightX = ri;
                if (rightX - leftW < 16) break;
            }
        }

        if (rightX - leftW >= 16)
        {
            int rightW = width - rightX;
            var left = leftW > 0 ? Fit(returned?.Left, leftW * rows) : null;
            var right = rightW > 0 ? Fit(returned?.Right, rightW * rows) : null;
            var mid = Fit(returned?.Mid, rows);
            for (int r = 0; r < rows; r++)
            {
                var row = data.Slice(r * width, width);
                if (left is not null) row.Slice(0, leftW).CopyTo(left.AsSpan(r * leftW, leftW));
                mid[r] = row[leftW];
                if (right is not null) row.Slice(rightX, rightW).CopyTo(right.AsSpan(r * rightW, rightW));
            }
            if (returned is { Full: null } && returned.Width == width && returned.Rows == rows
                && returned.LeftW == leftW && returned.RightX == rightX) return returned;
            return new RoundStrip(width, rows, null, left, right, mid, leftW, rightX);
        }

        var full = Fit(returned?.Full, width * rows);
        data.Slice(0, width * rows).CopyTo(full);
        if (returned is not null && returned.Full == full && returned.Width == width && returned.Rows == rows) return returned;
        return new RoundStrip(width, rows, full, null, null, null, 0, width);
    }

    public void ApplyRow(int r, int dx, Span<float> coverage)
    {
        if (Full is { } full)
        {
            Kernels.Multiply(coverage, new ReadOnlySpan<float>(full, r * Width + dx, coverage.Length));
            return;
        }
        int end = dx + coverage.Length;
        if (dx < LeftW)
        {
            int lEnd = Math.Min(end, LeftW);
            int lLen = lEnd - dx;
            Kernels.Multiply(coverage.Slice(0, lLen), new ReadOnlySpan<float>(Left!, r * LeftW + dx, lLen));
        }
        int mStart = Math.Max(dx, LeftW);
        int mEnd = Math.Min(end, RightX);
        if (mStart < mEnd)
        {
            float mv = Mid![r];
            if (mv == 0f)
            {
                coverage.Slice(mStart - dx, mEnd - mStart).Clear();
            }
            else if (mv != 1f)
            {
                var s = coverage.Slice(mStart - dx, mEnd - mStart);
                for (int i = 0; i < s.Length; i++) s[i] *= mv;
            }
        }
        if (end > RightX)
        {
            int rStart = Math.Max(dx, RightX);
            int rLen = end - rStart;
            Kernels.Multiply(coverage.Slice(rStart - dx, rLen), new ReadOnlySpan<float>(Right!, r * RightW + (rStart - RightX), rLen));
        }
    }

    public void EmitRow(int r, int y, int tx, int colOff, int colLen, CoverageSink sink)
    {
        if (Full is { } full)
        {
            sink.Row(y, tx + colOff, full.AsSpan(r * Width + colOff, colLen));
            return;
        }
        int colEnd = colOff + colLen;
        if (colOff < LeftW)
        {
            int lEnd = Math.Min(colEnd, LeftW);
            sink.Row(y, tx + colOff, Left!.AsSpan(r * LeftW + colOff, lEnd - colOff));
        }
        int mStart = Math.Max(colOff, LeftW);
        int mEnd = Math.Min(colEnd, RightX);
        if (mStart < mEnd)
        {
            float mv = Mid![r];
            if (mv > 0f) sink.Run(y, tx + mStart, mEnd - mStart, mv);
        }
        if (colEnd > RightX)
        {
            int rStart = Math.Max(colOff, RightX);
            sink.Row(y, tx + rStart, Right!.AsSpan(r * RightW + (rStart - RightX), colEnd - rStart));
        }
    }
}

/// <summary>
/// 轴对齐圆角矩形裁剪的紧凑蒙版：只保存顶部与底部圆角条带（水平行程压缩）以及左右边未对齐整像素时的单行中间覆盖率，
/// 中间纯矩形行不再分配整幅 <c>float[W×H]</c> 数组；可跨同帧多次裁剪、多线程条带与跨帧只读复用。
/// </summary>
internal sealed class RoundRectMask
{
    public RoundRectMask(PixelRect rect, int topEnd, int botStart, RoundStrip? topStrip, RoundStrip? midStrip, RoundStrip? botStrip)
    {
        Rect = rect;
        TopEnd = topEnd;
        BotStart = botStart;
        TopStrip = topStrip;
        MidStrip = midStrip;
        BotStrip = botStrip;
    }

    public PixelRect Rect { get; }
    public int TopEnd { get; }
    public int BotStart { get; }
    public RoundStrip? TopStrip { get; }
    public RoundStrip? MidStrip { get; }
    public RoundStrip? BotStrip { get; }
    public int Floats => (TopStrip?.Floats ?? 0) + (MidStrip?.Floats ?? 0) + (BotStrip?.Floats ?? 0);

    public bool HasMaskAt(int y) =>
        y < TopEnd ? TopStrip is not null
        : y >= BotStart ? BotStrip is not null
        : MidStrip is not null;

    public void Apply(int y, int x, Span<float> coverage)
    {
        int dx = x - Rect.X;
        if (y < TopEnd)
        {
            TopStrip?.ApplyRow(y - Rect.Y, dx, coverage);
        }
        else if (y >= BotStart)
        {
            BotStrip?.ApplyRow(y - BotStart, dx, coverage);
        }
        else
        {
            MidStrip?.ApplyRow(0, dx, coverage);
        }
    }
}

/// <summary>
/// 裁剪状态：一个像素矩形 + 可选的 alpha 蒙版（整幅路径蒙版，或紧凑圆角条带蒙版链）。不可变，Save/Restore 时按引用保存。
/// 轴对齐、对齐到像素的矩形裁剪只收缩 <see cref="Bounds"/>，不生成蒙版。
/// </summary>
internal sealed class ClipState
{
    /// <summary>空的裁剪（不绘制任何像素）。不可变，可以安全共享，避免每次清空裁剪都分配一个实例。</summary>
    public static readonly ClipState Empty = new ClipState(default);

    public ClipState(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default)
    {
        Bounds = bounds;
        Mask = mask;
        MaskRect = maskRect;
    }

    public ClipState(PixelRect bounds, RoundRectMask roundMask, ClipState? parent, int roundOffsetX = 0, int roundOffsetY = 0)
    {
        Bounds = bounds;
        RoundMask = roundMask;
        Parent = parent;
        _roundOffsetX = roundOffsetX;
        _roundOffsetY = roundOffsetY;
    }

    int _roundOffsetX;
    int _roundOffsetY;

    public PixelRect Bounds { get; private set; }
    public float[]? Mask { get; private set; }
    public PixelRect MaskRect { get; private set; }
    public RoundRectMask? RoundMask { get; private set; }
    public ClipState? Parent { get; private set; }

    public void Reset(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default)
    {
        Bounds = bounds;
        Mask = mask;
        MaskRect = maskRect;
        RoundMask = null;
        Parent = null;
        _roundOffsetX = 0;
        _roundOffsetY = 0;
    }

    public void Reset(PixelRect bounds, RoundRectMask roundMask, ClipState? parent, int roundOffsetX = 0, int roundOffsetY = 0)
    {
        Bounds = bounds;
        Mask = null;
        MaskRect = default;
        RoundMask = roundMask;
        Parent = parent;
        _roundOffsetX = roundOffsetX;
        _roundOffsetY = roundOffsetY;
    }

    public void ClearReferences()
    {
        Mask = null;
        RoundMask = null;
        Parent = null;
    }

    public bool IsEmpty => Bounds.IsEmpty;

    /// <summary>是否带有任意非矩形裁剪蒙版（整幅路径蒙版或圆角条带蒙版链）。</summary>
    public bool HasMask => Mask is not null || RoundMask is not null || Parent is not null;

    /// <summary>指定设备行 <paramref name="y"/> 是否需要施加裁剪蒙版；圆角矩形中间像素对齐行返回 false，可走纯色快路径。</summary>
    public bool HasMaskAt(int y)
    {
        if (Mask is not null) return true;
        if (RoundMask is { } rm && rm.HasMaskAt(y - _roundOffsetY)) return true;
        return Parent is { } p && p.HasMaskAt(y);
    }

    /// <summary>[y0, y1) 中是否有任何一行需要施加蒙版。</summary>
    public bool HasMaskIn(int y0, int y1)
    {
        for (int y = y0; HasMask && y < y1; y++)
            if (HasMaskAt(y)) return true;
        return false;
    }

    /// <summary>把蒙版乘到一行覆盖率上。</summary>
    public void Apply(int y, int x, Span<float> coverage)
    {
        Parent?.Apply(y, x, coverage);
        RoundMask?.Apply(y - _roundOffsetY, x - _roundOffsetX, coverage);
        if (Mask is not null)
        {
            int offset = (y - MaskRect.Y) * MaskRect.Width + (x - MaskRect.X);
            Kernels.Multiply(coverage, new ReadOnlySpan<float>(Mask, offset, coverage.Length));
        }
    }

    /// <summary>
    /// 收缩裁剪矩形。新的裁剪覆盖当前裁剪（交集不变）时直接返回当前实例：局部重绘时损伤矩形通常远小于各元素的裁剪，
    /// 每条 ClipRect 都不必分配。
    /// </summary>
    public ClipState WithBounds(PixelRect bounds)
    {
        var intersection = Bounds.Intersect(bounds);
        if (intersection.Equals(Bounds)) return this;
        return RoundMask is not null
            ? new ClipState(intersection, RoundMask, Parent, _roundOffsetX, _roundOffsetY)
            : new ClipState(intersection, Mask, MaskRect);
    }

    /// <summary>配合外部帧内对象池收缩裁剪矩形，零堆分配。</summary>
    public ClipState WithBoundsPooled(PixelRect bounds, ClipState pooled)
    {
        var intersection = Bounds.Intersect(bounds);
        if (intersection.Equals(Bounds)) return this;
        if (RoundMask is not null) pooled.Reset(intersection, RoundMask, Parent, _roundOffsetX, _roundOffsetY);
        else pooled.Reset(intersection, Mask, MaskRect);
        return pooled;
    }
}

/// <summary>把覆盖率写入浮点蒙版（可选乘上已有裁剪）。</summary>
internal sealed class MaskSink : CoverageSink
{
    float[] _mask = Array.Empty<float>();
    int _offset;
    PixelRect _rect;
    ClipState? _multiplyBy;

    public MaskSink() { }

    public MaskSink(float[] mask, PixelRect rect, ClipState? multiplyBy) => Reset(mask, rect, multiplyBy);

    public MaskSink Reset(float[] mask, PixelRect rect, ClipState? multiplyBy = null, int offset = 0)
    {
        _mask = mask; _offset = offset; _rect = rect; _multiplyBy = multiplyBy;
        return this;
    }

    public override void Row(int y, int x, Span<float> coverage)
    {
        _multiplyBy?.Apply(y, x, coverage);
        coverage.CopyTo(new Span<float>(_mask, _offset + (y - _rect.Y) * _rect.Width + (x - _rect.X), coverage.Length));
    }
}

/// <summary>
/// 把覆盖率按 <see cref="ScalarKernels.ToByte"/> 量化后写入 A8 缓冲（行距 <c>stride</c>，<c>offset</c> 处对应 <c>rect</c> 的左上角）。
/// GPU 后端用它把路径掩码直接光栅化进图集页的 CPU 影子副本。
/// </summary>
internal sealed class ByteMaskSink : CoverageSink
{
    byte[] _data = Array.Empty<byte>();
    int _offset, _stride;
    PixelRect _rect;
    float _exponent = 1f;

    public ByteMaskSink Reset(byte[] data, int offset, int stride, PixelRect rect, float edgeExponent = 1f)
    {
        _data = data; _offset = offset; _stride = stride; _rect = rect; _exponent = edgeExponent;
        return this;
    }

    public override void Row(int y, int x, Span<float> coverage)
    {
        int o = _offset + (y - _rect.Y) * _stride + (x - _rect.X);
        if (_exponent != 1f) EdgeCoverage.Apply(coverage, _exponent);
        int len = coverage.Length;
        int i = 0;
        var dst = _data.AsSpan(o, len);
        if (Vector128.IsHardwareAccelerated && len >= 4)
        {
            var v255 = Vector128.Create(255f);
            var vHalf = Vector128.Create(0.5f);
            var vZero = Vector128<float>.Zero;
            ref float srcRef = ref MemoryMarshal.GetReference(coverage);
            ref byte dstRef = ref MemoryMarshal.GetReference(dst);
            for (; i <= len - 4; i += 4)
            {
                var v = Vector128.LoadUnsafe(ref srcRef, (nuint)i);
                v = Vector128.Min(Vector128.Max(v * v255 + vHalf, vZero), v255);
                var iv = Vector128.ConvertToInt32(v).AsUInt32();
                var n16 = Vector128.Narrow(iv, iv);
                uint packed = Vector128.Narrow(n16, n16).AsUInt32().ToScalar();
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dstRef, i), packed);
            }
        }
        for (; i < len; i++) dst[i] = ScalarKernels.ToByte(coverage[i]);
    }

    public override void Run(int y, int x, int length, float coverage)
    {
        if (length <= 0) return;
        float c = _exponent != 1f ? EdgeCoverage.Map(coverage, _exponent) : coverage;
        byte b = ScalarKernels.ToByte(c);
        int o = _offset + (y - _rect.Y) * _stride + (x - _rect.X);
        _data.AsSpan(o, length).Fill(b);
    }
}

internal static class Blur
{
    /// <summary>
    /// 近似高斯模糊（就地）：三次盒式模糊，每像素开销与 σ 无关。
    /// 盒宽按 σ 选取（W. M. Wells, 1986；三次盒式卷积与高斯的偏差小于 3%）。边界按钳制处理。
    /// </summary>
    public static void Gaussian(float[] data, int width, int height, float sigma, int originX = 0, int originY = 0)
    {
        if (sigma < 0.3f || width <= 0 || height <= 0) return;
        // σ 较大时结果很平滑：降采样 k 倍后模糊（σ/k ≥ 2），再双线性放大，开销降为约 1/k²
        int k = DownsampleFactor(sigma);
        if (k >= 2)
        {
            Downsampled(data, width, height, sigma, k, originX, originY);
            return;
        }
        BoxBlur(data, width, height, sigma);
    }

    /// <summary><see cref="Gaussian"/> 的降采样倍数（σ/k ≥ 2，至多 8）；小于 2 时为 1（不降采样）。</summary>
    public static int DownsampleFactor(float sigma)
    {
        int k = Math.Min(8, (int)(sigma / 2));
        return k >= 2 ? k : 1;
    }

    /// <summary>
    /// 模糊结果在一个像素处依赖的输入范围（设备像素，单侧）：三次盒式模糊的半径之和；降采样 k 倍时再加上块平均与双线性放大用到的
    /// 两个低分辨率像素。工作区边界离输出区至少这么远时，边界处的钳制不影响输出。
    /// </summary>
    public static int Support(float sigma, int k)
    {
        if (sigma < 0.3f) return 0;
        Span<int> boxes = stackalloc int[3];
        BoxSizes(k > 1 ? sigma / k : sigma, boxes);
        int r = 0;
        foreach (var size in boxes) r += Math.Max(0, (size - 1) / 2);
        return k > 1 ? k * (r + 2) : r;
    }

    /// <summary>
    /// 降采样路径。<paramref name="originX"/>、<paramref name="originY"/> 是数据左上角的绝对设备坐标（调用方保证是 k 的倍数，宽高也是，
    /// 否则只是退化为与起点相关）：块网格与放大时的插值位置都由绝对坐标决定，所以结果与工作区从哪里开始无关。
    /// </summary>
    static void Downsampled(float[] data, int width, int height, float sigma, int k, int originX, int originY)
    {
        int lw = (width + k - 1) / k, lh = (height + k - 1) / k;
        var low = new float[lw * lh];
        // 每块按行优先顺序求和；完整的块 4 个一组同时累加（各块自己的加法顺序不变，只是隐藏加法延迟）
        int fullBlocks = width / k;
        for (int ly = 0; ly < lh; ly++)
        {
            int y0 = ly * k, y1 = Math.Min(height, y0 + k);
            int lx = 0;
            for (; lx + 4 <= fullBlocks; lx += 4)
            {
                float s0 = 0, s1 = 0, s2 = 0, s3 = 0;
                for (int y = y0; y < y1; y++)
                {
                    int o = y * width + lx * k;
                    for (int x = 0; x < k; x++)
                    {
                        s0 += data[o + x];
                        s1 += data[o + k + x];
                        s2 += data[o + 2 * k + x];
                        s3 += data[o + 3 * k + x];
                    }
                }
                int count = (y1 - y0) * k;
                int lo = ly * lw + lx;
                low[lo] = s0 / count;
                low[lo + 1] = s1 / count;
                low[lo + 2] = s2 / count;
                low[lo + 3] = s3 / count;
            }
            for (; lx < lw; lx++)
            {
                float sum = 0;
                int x0 = lx * k, x1 = Math.Min(width, x0 + k);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++) sum += data[y * width + x];
                low[ly * lw + lx] = sum / ((y1 - y0) * (x1 - x0));
            }
        }
        BoxBlur(low, lw, lh, sigma / k);
        UpsampleInto(low, lw, lh, k, ShadowRasterizer.FloorDiv(originX, k), ShadowRasterizer.FloorDiv(originY, k), originX, originY, data, width, height);
    }

    /// <summary>对低分辨率蒙版直接做三次盒式模糊（σ 以低分辨率像素计）。</summary>
    internal static void BoxBlurLow(float[] data, int width, int height, float sigma)
    {
        if (sigma < 0.3f || width <= 0 || height <= 0) return;
        BoxBlur(data, width, height, sigma);
    }

    /// <summary>
    /// 把低分辨率蒙版（每像素覆盖 <paramref name="k"/>×<paramref name="k"/> 个设备像素；低分辨率像素 i 覆盖绝对设备坐标 [i·k, (i+1)·k)，
    /// 数组左上角为低分辨率坐标 (<paramref name="lowX"/>, <paramref name="lowY"/>)）双线性放大到绝对设备坐标
    /// (<paramref name="destX"/>, <paramref name="destY"/>) 起的 <paramref name="width"/>×<paramref name="height"/> 区域。
    /// 插值位置 (X + 0.5)/k − 0.5 由绝对坐标 X 求得，结果与目标区域从哪里开始无关。
    /// </summary>
    internal static void UpsampleInto(float[] low, int lw, int lh, int k, int lowX, int lowY, int destX, int destY, float[] dest, int width, int height)
    {
        float inv = 1f / k;
        var xa = new int[width];
        var xb = new int[width];
        var tx = new float[width];
        for (int x = 0; x < width; x++)
        {
            float fx = (destX + x + 0.5f) * inv - 0.5f;
            float fl = MathF.Floor(fx);
            tx[x] = fx - fl;
            int x0 = (int)fl - lowX;
            xa[x] = Math.Max(0, Math.Min(lw - 1, x0));
            xb[x] = Math.Max(0, Math.Min(lw - 1, x0 + 1));
        }
        var rows = new UpsampleRows(low, lw, xa, xb, tx);
        for (int y = 0; y < height; y++)
        {
            float fy = (destY + y + 0.5f) * inv - 0.5f;
            float fl = MathF.Floor(fy);
            float ty = fy - fl;
            int y0 = (int)fl - lowY;
            int ya = Math.Max(0, Math.Min(lh - 1, y0)), yb = Math.Max(0, Math.Min(lh - 1, y0 + 1));
            var top = rows.Get(ya, keep: -1);
            var bottom = rows.Get(yb, keep: ya);
            Kernels.Lerp(top, bottom, ty, new Span<float>(dest, y * width, width));
        }
    }

    /// <summary>水平插值后的低分辨率行，缓存最近两行（放大时行号单调不减）。</summary>
    sealed class UpsampleRows
    {
        readonly float[] _low;
        readonly int _lw;
        readonly int[] _xa, _xb;
        readonly float[] _tx;
        readonly float[][] _rows;
        readonly int[] _index = { -1, -1 };

        public UpsampleRows(float[] low, int lw, int[] xa, int[] xb, float[] tx)
        {
            _low = low; _lw = lw; _xa = xa; _xb = xb; _tx = tx;
            _rows = new[] { new float[tx.Length], new float[tx.Length] };
        }

        public float[] Get(int ly, int keep)
        {
            if (_index[0] == ly) return _rows[0];
            if (_index[1] == ly) return _rows[1];
            int slot = _index[0] == keep ? 1 : 0;
            var row = _rows[slot];
            int o = ly * _lw;
            for (int x = 0; x < row.Length; x++)
            {
                float a = _low[o + _xa[x]];
                row[x] = a + (_low[o + _xb[x]] - a) * _tx[x];
            }
            _index[slot] = ly;
            return row;
        }
    }

    /// <summary>定点刻度：盒式模糊在 2^20 的整数刻度上求滑动和。整数加法满足结合律，每个输出只取决于它的窗口，与行从哪里开始无关。</summary>
    const float FixedScale = 1 << 20;

    /// <summary>
    /// 盒式模糊专用的有界可清理缓冲池（单块 ≤ 2 MiB、总驻留 ≤ 4 MiB）：
    /// 既免除高频小阴影反复向 LOH 分配，又避免静态 <c>ConfigurableArrayPool</c> 永久扣留数十 MB 内存。
    /// </summary>
    static readonly BoundedBufferPool<int> s_blurPool = new(
        maxArrayLength: 1 << 19,
        maxTotalBytes: 4L << 20,
        maxArraysPerBucket: 4);

    internal static void ClearPool() => s_blurPool.Clear();
    internal static long PoolBytes => s_blurPool.PooledBytes;

    static void BoxBlur(float[] data, int width, int height, float sigma)
    {
        Span<int> boxes = stackalloc int[3];
        BoxSizes(sigma, boxes);
        int n = width * height;
        // 使用有界专用池，既免除频繁 LOH 分配，又防止 ArrayPool.Shared 在所有工作线程上常驻数十 MB 缓冲
        var pool = s_blurPool;
        var q = pool.Rent(n);
        var o = pool.Rent(n);
        var sums = ArrayPool<long>.Shared.Rent(width);
        try
        {
            for (int i = 0; i < n; i++)
            {
                float v = data[i];
                // 覆盖率在 [0, 1]；NaN 与越界值钳制（定点值不超过 2^20，求和不溢出）
                q[i] = !(v > 0) ? 0 : v >= 1 ? (int)FixedScale : (int)(v * FixedScale + 0.5f);
            }
            foreach (var size in boxes)
            {
                int r = (size - 1) / 2;
                // 水平：逐行 q → o
                for (int y = 0; y < height; y++)
                    BoxLine(new ReadOnlySpan<int>(q, y * width, width), new Span<int>(o, y * width, width), r);
                (q, o) = (o, q);
                // 垂直：按行推进每列的滑动和（与逐列调用 BoxLine 的整数和完全相同，但按行连续访问内存）
                BoxColumns(q, o, width, height, r, sums);
                (q, o) = (o, q);
            }
            const float inv = 1 / FixedScale;
            for (int i = 0; i < n; i++) data[i] = q[i] * inv;
        }
        finally
        {
            pool.Return(q);
            pool.Return(o);
            ArrayPool<long>.Shared.Return(sums);
        }
    }

    static void BoxSizes(float sigma, Span<int> sizes)
    {
        int n = sizes.Length;
        double wIdeal = Math.Sqrt(12 * sigma * sigma / n + 1);
        int wl = (int)Math.Floor(wIdeal);
        if (wl % 2 == 0) wl--;
        int wu = wl + 2;
        double mIdeal = (12 * sigma * sigma - n * wl * wl - 4 * n * wl - 3 * n) / (-4.0 * wl - 4);
        int m = (int)Math.Round(mIdeal);
        for (int i = 0; i < n; i++) sizes[i] = i < m ? wl : wu;
    }

    /// <summary>
    /// 半径为 r 的滑动平均（窗口 2r+1），边界钳制。整数滑动和是精确的；平均值按 ⌊和 / (2r+1) + 0.5⌋ 取整，只取决于和本身。
    /// </summary>
    static void BoxLine(ReadOnlySpan<int> src, Span<int> dst, int r)
    {
        int n = src.Length;
        if (r <= 0) { src.CopyTo(dst); return; }
        double inv = 1.0 / (2 * r + 1);
        long first = src[0], last = src[n - 1];
        long sum = (r + 1) * first;
        for (int i = 0; i < r; i++) sum += src[Math.Min(i, n - 1)];
        for (int i = 0; i < n; i++)
        {
            int add = i + r, sub = i - r - 1;
            sum += add < n ? src[add] : last;
            sum -= sub >= 0 ? src[sub] : first;
            dst[i] = (int)Math.Floor(sum * inv + 0.5);
        }
    }

    /// <summary>
    /// 对每一列做与 <see cref="BoxLine"/> 相同的滑动平均（边界钳制到首行 / 末行），但按行推进：
    /// <paramref name="sums"/> 保存每列的当前窗口和，每输出一行只加入一行、减去一行，内存访问连续。
    /// </summary>
    static void BoxColumns(int[] src, int[] dst, int width, int height, int r, long[] sums)
    {
        int n = width * height;
        if (r <= 0) { Array.Copy(src, dst, n); return; }
        double inv = 1.0 / (2 * r + 1);
        int lastRow = (height - 1) * width;
        for (int x = 0; x < width; x++) sums[x] = (long)(r + 1) * src[x];
        for (int i = 0; i < r; i++)
        {
            int row = Math.Min(i, height - 1) * width;
            for (int x = 0; x < width; x++) sums[x] += src[row + x];
        }
        for (int y = 0; y < height; y++)
        {
            int add = y + r, sub = y - r - 1;
            int addRow = add < height ? add * width : lastRow;
            int subRow = sub >= 0 ? sub * width : 0;
            int outRow = y * width;
            for (int x = 0; x < width; x++)
            {
                long sum = sums[x] + src[addRow + x] - src[subRow + x];
                sums[x] = sum;
                dst[outRow + x] = (int)Math.Floor(sum * inv + 0.5);
            }
        }
    }
}
