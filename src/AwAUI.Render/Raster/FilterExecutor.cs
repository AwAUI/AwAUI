using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading.Tasks;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 在 CPU 上执行 <see cref="FilterPlan"/>（软件后端的滤镜图层与背景滤镜）。中间图像是 8 位预乘 RGBA（通道顺序 R、G、B、A，与表面格式无关），
/// 每一步按浮点计算、用 <see cref="ScalarKernels.ToByte"/> 量化，与 GPU 后端写入 8 位纹理的结果只差舍入。
/// 一个实例同一时间只服务一次渲染。
/// </summary>
internal sealed unsafe class FilterExecutor
{
    readonly List<FilterImage> _images = new();
    readonly List<FilterPass> _passes = new();
    byte[]?[] _buffers = new byte[]?[8];
    int[] _lastUse = new int[8];
    readonly List<byte[]> _freeBuffers = new();
    long _freeBufferBytes;
    const long MaxPooledBytes = 16L << 20;

    /// <summary>滤镜内部并行最大线程数；1 表示串行（避免单线程基准或分带工作线程内触发嵌套 Parallel.For）。</summary>
    public int MaxThreads { get; set; } = Environment.ProcessorCount;

    readonly ConcurrentBag<Vector4[]> _blurXPool = new();
    readonly ConcurrentBag<BlurYScratch> _blurYPool = new();
    readonly ConcurrentBag<DropShadowScratch> _dropShadowPool = new();
    const int MaxPooledRowVectors = 4096;
    const int MaxPooledBlurYVectors = 65536;

    public void ClearPools()
    {
        _freeBuffers.Clear();
        _freeBufferBytes = 0;
        _blurXPool.Clear();
        _blurYPool.Clear();
        _dropShadowPool.Clear();
        _rowA = Array.Empty<Vector4>();
        _rowB = Array.Empty<Vector4>();
        _rows = null;
        _blurMinusRows = null;
        _blurPlusRows = null;
    }

    sealed class BlurYScratch
    {
        public Vector4[][] Rows = Array.Empty<Vector4[]>();
        public Vector4[][] MinusRows = Array.Empty<Vector4[]>();
        public Vector4[][] PlusRows = Array.Empty<Vector4[]>();
        public int CapacityVectors;

        public void Ensure(int window, int radius, int width)
        {
            if (Rows.Length < window) Rows = new Vector4[window][];
            int w = Math.Max(width, 16);
            int total = 0;
            for (int i = 0; i < window; i++)
            {
                if (Rows[i] is null || Rows[i].Length < width) Rows[i] = new Vector4[w];
                total += Rows[i].Length;
            }
            CapacityVectors = total;
            if (MinusRows.Length <= radius) MinusRows = new Vector4[radius + 1][];
            if (PlusRows.Length <= radius) PlusRows = new Vector4[radius + 1][];
        }
    }

    sealed class DropShadowScratch
    {
        public Vector4[] A = Array.Empty<Vector4>();
        public Vector4[] S = Array.Empty<Vector4>();
    }

    int EffectiveStripes(int maxByRows) => MaxThreads <= 1 ? 1 : Math.Min(MaxThreads, maxByRows);

    /// <summary>
    /// 执行 <paramref name="filter"/>：输入图像是设备矩形 <paramref name="input"/>（与 <paramref name="limit"/> 求交），像素取自
    /// <paramref name="source"/>（预乘，表面格式，左上角在设备坐标 <paramref name="sourceRect"/> 处；之外为透明黑）。
    /// <paramref name="contextShape"/> 是液态玻璃操作的默认形状（局部坐标，见 <see cref="FilterPlan.Build"/>）。
    /// 返回结果位图（表面格式、预乘）及其设备矩形；工作量（像素 × 采样数）加到 <paramref name="work"/>，加上之后超出 <paramref name="budget"/> 时
    /// 不执行并返回 null。结果为空时也返回 null（<paramref name="resultRect"/> 为空）。
    /// </summary>
    public Bitmap? Run(Filter filter, in Matrix3x2 ctm, Bitmap source, PixelRect sourceRect, PixelRect input, PixelRect limit,
        Action<string>? degraded, ref long work, long budget, out PixelRect resultRect, PixelRect? outputDemand = null, RoundRect? contextShape = null)
    {
        var buf = RunToRgbaBuffer(filter, ctm, source, sourceRect, input, limit, degraded, ref work, budget, out resultRect, outputDemand, contextShape);
        if (buf is null) return null;
        try
        {
            return Store(buf, resultRect, source.Format);
        }
        finally
        {
            ReturnBuffer(buf);
        }
    }

    /// <summary>
    /// 与 <see cref="Run"/> 相同，但直接返回借自内部复用池的 8 位预乘 RGBA 缓冲（避免中间位图分配与像素格式往返拷贝）；
    /// 返回非 null 时调用方负责调用 <see cref="ReturnBuffer"/> 归还。
    /// </summary>
    public byte[]? RunToRgbaBuffer(Filter filter, in Matrix3x2 ctm, Bitmap source, PixelRect sourceRect, PixelRect input, PixelRect limit,
        Action<string>? degraded, ref long work, long budget, out PixelRect resultRect, PixelRect? outputDemand = null,
        RoundRect? contextShape = null, bool pruneInput = false)
    {
        resultRect = default;
        int last = FilterPlan.Build(filter, ctm, input.Intersect(limit), limit, _images, _passes, degraded, outputDemand, contextShape, pruneInput);
        long cost = PlanCost();
        if (work + cost > budget)
        {
            work += cost;
            return null;
        }
        work += cost;
        if (_buffers.Length < _images.Count) Array.Resize(ref _buffers, _images.Count);
        if (_lastUse.Length < _images.Count) Array.Resize(ref _lastUse, _images.Count);
        Array.Clear(_lastUse, 0, _images.Count);
        try
        {
            var src = _images[0].Rect;
            _buffers[0] = Load(source, sourceRect, src);
            // 每张中间图像最后一次被读取的步骤：之后立即归还
            for (int i = 0; i < _passes.Count; i++)
            {
                var p = _passes[i];
                _lastUse[p.Input] = i;
                if (p is DropShadowPass ds) _lastUse[ds.Input2] = i;
            }
            for (int i = 0; i < _passes.Count; i++)
            {
                var p = _passes[i];
                var outRect = _images[p.Output].Rect;
                var buffer = RentRaw(outRect, clear: false);
                if (!outRect.IsEmpty) Execute(p, buffer, outRect);
                _buffers[p.Output] = buffer;
                if (_lastUse[p.Input] == i && p.Input != last) Return(p.Input);
                if (p is DropShadowPass ds && _lastUse[ds.Input2] == i && ds.Input2 != last) Return(ds.Input2);
            }
            resultRect = _images[last].Rect;
            if (resultRect.IsEmpty) return null;
            var finalBuf = _buffers[last];
            _buffers[last] = null; // 移交给调用方归还
            return finalBuf;
        }
        finally
        {
            for (int i = 0; i < _images.Count; i++) Return(i);
        }
    }

    public void ReturnBuffer(byte[] buffer)
    {
        if (buffer is null) return;
        if (buffer.Length > MaxPooledBytes) return;
        while (_freeBuffers.Count >= 6 || _freeBufferBytes + buffer.Length > MaxPooledBytes)
        {
            if (_freeBuffers.Count == 0) break;
            int idx = _freeBuffers.Count - 1;
            _freeBufferBytes -= _freeBuffers[idx].Length;
            _freeBuffers.RemoveAt(idx);
        }
        _freeBuffers.Add(buffer);
        _freeBufferBytes += buffer.Length;
    }

    long Area(int image) => (long)_images[image].Rect.Width * _images[image].Rect.Height;

    /// <summary>
    /// 计划的总工作量：输出像素 × 每像素的读取次数（模糊为核宽度、降采样为 k²）× 4（每次读取是四个通道的浮点运算，
    /// 比光栅化的一个单元贵得多，按通道计入 <see cref="RasterContext.MaxWorkPerFrame"/>）。
    /// </summary>
    public long PlanCost()
    {
        long cost = 0;
        foreach (var p in _passes)
        {
            long area = Area(p.Output);
            long taps = p switch
            {
                BlurXPass bx => 2 * bx.Radius + 1,
                BlurYPass by => 2 * by.Radius + 1,
                DownsamplePass d => (long)d.Scale * d.Scale,
                UpsamplePass => 4,
                DropShadowPass => 2,
                ColorMatrixPass => 1,
                // 距离场与透镜剖面（约 4 次读取的代价）+ 双线性 4 次读取（色散时 12 次）
                GlassPass g => g.Params[GlassMath.Dispersion] > 0 ? 16 : 8,
            };
            cost += area * taps * 4;
        }
        return cost;
    }

    byte[] RentRaw(PixelRect r, bool clear)
    {
        int n = Math.Max(4, Math.Max(0, r.Width) * Math.Max(0, r.Height) * 4);
        int best = -1;
        for (int i = 0; i < _freeBuffers.Count; i++)
        {
            int len = _freeBuffers[i].Length;
            if (len >= n && (best < 0 || len < _freeBuffers[best].Length)) best = i;
        }
        byte[] b;
        if (best >= 0)
        {
            b = _freeBuffers[best];
            _freeBuffers.RemoveAt(best);
            _freeBufferBytes -= b.Length;
        }
        else
        {
            // 按 4 KB 向上取整，避免尺寸微调时反复扩容；不要求清零时跳过无意义的大数组清零
            int alloc = (n + 4095) & ~4095;
#if NET8_0_OR_GREATER
            b = clear ? new byte[alloc] : GC.AllocateUninitializedArray<byte>(alloc);
            return b;
#else
            b = new byte[alloc];
#endif
        }
        if (clear) Array.Clear(b, 0, n);
        return b;
    }

    void Return(int index)
    {
        if (index >= _buffers.Length) return;
        var b = _buffers[index];
        if (b is null) return;
        _buffers[index] = null;
        ReturnBuffer(b);
    }

    /// <summary>把表面位图中 <paramref name="rect"/> 的像素复制为 RGBA 顺序（源之外为 0）。</summary>
    byte[] Load(Bitmap source, PixelRect sourceRect, PixelRect rect)
    {
        var overlap = rect.Intersect(sourceRect);
        bool fullCover = overlap.Equals(rect);
        var buf = RentRaw(rect, clear: !fullCover);
        if (overlap.IsEmpty) return buf;
        bool bgra = source.Format == PixelFormat.Bgra8888;
        int ox = overlap.X - sourceRect.X;
        int dx = overlap.X - rect.X;
        int width = overlap.Width;
        int rectW = rect.Width;
        int y0 = overlap.Y;
        int rows = overlap.Height;

        void CopyRows(int rStart, int rEnd)
        {
            for (int r = rStart; r < rEnd; r++)
            {
                int y = y0 + r;
                var srcRow = source.GetRow(y - sourceRect.Y);
                var dstSpan = buf.AsSpan(((y - rect.Y) * rectW + dx) * 4, width * 4);
                var srcSpan = srcRow.Slice(ox * 4, width * 4);
                if (!bgra)
                {
                    srcSpan.CopyTo(dstSpan);
                }
                else
                {
                    int x = 0;
                    if (Vector128.IsHardwareAccelerated && width >= 4)
                    {
                        var mask = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
                        ref byte sr = ref MemoryMarshal.GetReference(srcSpan);
                        ref byte dr = ref MemoryMarshal.GetReference(dstSpan);
                        int byteEnd = (width & ~3) * 4;
                        for (int b = 0; b < byteEnd; b += 16)
                            Vector128.Shuffle(Vector128.LoadUnsafe(ref sr, (nuint)b), mask).StoreUnsafe(ref dr, (nuint)b);
                        x = width & ~3;
                    }
                    var s32 = MemoryMarshal.Cast<byte, uint>(srcSpan);
                    var d32 = MemoryMarshal.Cast<byte, uint>(dstSpan);
                    for (; x < width; x++)
                    {
                        uint v = s32[x];
                        d32[x] = (v & 0xFF00FF00u) | ((v & 0x00FF0000u) >> 16) | ((v & 0x000000FFu) << 16);
                    }
                }
            }
        }

        int stripes = (long)width * rows >= 65536 && rows >= 8 ? EffectiveStripes(rows / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes, s =>
            {
                int a = s * rows / stripes;
                int b = (s + 1) * rows / stripes;
                CopyRows(a, b);
            });
        }
        else
        {
            CopyRows(0, rows);
        }
        return buf;
    }

    static Bitmap Store(byte[] buf, PixelRect rect, PixelFormat format)
    {
        var bmp = new Bitmap(rect.Size, format);
        bool bgra = format == PixelFormat.Bgra8888;
        for (int y = 0; y < rect.Height; y++)
        {
            var row = bmp.GetRow(y);
            int s = y * rect.Width * 4;
            for (int x = 0; x < rect.Width; x++, s += 4)
            {
                int d = x * 4;
                if (bgra)
                {
                    row[d] = buf[s + 2]; row[d + 1] = buf[s + 1]; row[d + 2] = buf[s]; row[d + 3] = buf[s + 3];
                }
                else
                {
                    row[d] = buf[s]; row[d + 1] = buf[s + 1]; row[d + 2] = buf[s + 2]; row[d + 3] = buf[s + 3];
                }
            }
        }
        return bmp;
    }

    // ---------------------------------------------------------------- 各步

    void Execute(in FilterPass p, byte[] dst, PixelRect outRect)
    {
        var inRect = _images[p.Input].Rect;
        var src = _buffers[p.Input]!;
        switch (p)
        {
            case ColorMatrixPass cm: ColorMatrix(src, inRect, dst, outRect, cm.Matrix); break;
            case DownsamplePass d: Downsample(src, inRect, dst, outRect, d.Scale); break;
            case BlurXPass bx: BlurX(src, inRect, dst, outRect, bx.Sigma, bx.Radius); break;
            case BlurYPass by: BlurY(src, inRect, dst, outRect, by.Sigma, by.Radius); break;
            case UpsamplePass u: Upsample(src, inRect, dst, outRect, u.Scale); break;
            case DropShadowPass ds:
                DropShadow(src, inRect, _buffers[ds.Input2]!, _images[ds.Input2].Rect, dst, outRect, ds.Color, ds.Dx, ds.Dy);
                break;
            case GlassPass g: Glass(src, inRect, dst, outRect, g.Params); break;
        }
    }

    const float K = 1 / 255f;

    Vector4[] _rowA = Array.Empty<Vector4>();
    Vector4[] _rowB = Array.Empty<Vector4>();

    static Vector4[] Ensure(ref Vector4[] row, int n)
    {
        if (row.Length < n) row = new Vector4[Math.Max(n, Math.Max(256, row.Length * 2))];
        return row;
    }

    /// <summary>
    /// 把图像第 <paramref name="y"/> 行中 [x0, x0 + n) 的像素转成浮点（范围外为透明黑）写入 <paramref name="dst"/>。
    /// 与逐像素读取的结果相同（每个通道 = 字节 × 1/255），只是不再逐像素检查范围。
    /// </summary>
    static void LoadRow(byte[] buf, PixelRect r, int y, int x0, int n, Vector4[] dst)
    {
        var span = new Span<Vector4>(dst, 0, n);
        if ((uint)(y - r.Y) >= (uint)r.Height)
        {
            span.Clear();
            return;
        }
        int a = Math.Max(x0, r.X), b = Math.Min(x0 + n, r.Right);
        if (b <= a)
        {
            span.Clear();
            return;
        }
        span.Slice(0, a - x0).Clear();
        span.Slice(b - x0).Clear();
        int o = ((y - r.Y) * r.Width + (a - r.X)) * 4;
        int start = a - x0, end = b - x0;
        fixed (byte* bp = buf)
        fixed (Vector4* dp = dst)
        {
            byte* sp = bp + o;
            Vector4* tp = dp + start;
            int count = end - start;
            if (Vector128.IsHardwareAccelerated)
            {
                var vk = Vector128.Create(K);
                for (int i = 0; i < count; i++, sp += 4)
                {
                    var v = Vector128.Create((float)sp[0], sp[1], sp[2], sp[3]) * vk;
                    tp[i] = v.AsVector4();
                }
            }
            else
            {
                for (int i = 0; i < count; i++, sp += 4)
                    tp[i] = new Vector4(sp[0] * K, sp[1] * K, sp[2] * K, sp[3] * K);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void WritePtr(byte* dst, Vector4 v)
    {
        dst[0] = ScalarKernels.ToByte(v.X);
        dst[1] = ScalarKernels.ToByte(v.Y);
        dst[2] = ScalarKernels.ToByte(v.Z);
        dst[3] = ScalarKernels.ToByte(v.W);
    }

    static void Write(byte[] buf, int o, Vector4 v)
    {
        buf[o] = ScalarKernels.ToByte(v.X);
        buf[o + 1] = ScalarKernels.ToByte(v.Y);
        buf[o + 2] = ScalarKernels.ToByte(v.Z);
        buf[o + 3] = ScalarKernels.ToByte(v.W);
    }

    /// <summary>颜色矩阵：反预乘 → 矩阵 → 钳制 → 预乘（与着色器 filterPass 的操作 0 相同）。</summary>
    internal static Vector4 ApplyMatrix(Vector4 c, float[] m)
    {
        float a = c.W;
        float r = 0, g = 0, b = 0;
        if (a > 0)
        {
            r = c.X / a; g = c.Y / a; b = c.Z / a;
        }
        float nr = Clamp01(m[0] * r + m[1] * g + m[2] * b + m[3] * a + m[4]);
        float ng = Clamp01(m[5] * r + m[6] * g + m[7] * b + m[8] * a + m[9]);
        float nb = Clamp01(m[10] * r + m[11] * g + m[12] * b + m[13] * a + m[14]);
        float na = Clamp01(m[15] * r + m[16] * g + m[17] * b + m[18] * a + m[19]);
        return new Vector4(nr * na, ng * na, nb * na, na);
    }

    static float Clamp01(float v) => v > 0 ? (v < 1 ? v : 1) : 0;

    void ColorMatrix(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, float[] m)
    {
        float m0 = m[0], m1 = m[1], m2 = m[2], m3 = m[3], m4 = m[4];
        float m5 = m[5], m6 = m[6], m7 = m[7], m8 = m[8], m9 = m[9];
        float m10 = m[10], m11 = m[11], m12 = m[12], m13 = m[13], m14 = m[14];
        float m15 = m[15], m16 = m[16], m17 = m[17], m18 = m[18], m19 = m[19];
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        int inX = inRect.X, inY = inRect.Y, inW = inRect.Width, inH = inRect.Height;
        int inRight = inRect.Right;

        void ProcessRows(int rStart, int rEnd)
        {
            for (int rowIdx = rStart; rowIdx < rEnd; rowIdx++)
            {
                int y = outY + rowIdx;
                int o = rowIdx * outW * 4;
                if ((uint)(y - inY) >= (uint)inH)
                {
                    float nr0 = Clamp01(m4), ng0 = Clamp01(m9), nb0 = Clamp01(m14), na0 = Clamp01(m19);
                    byte br = ScalarKernels.ToByte(nr0 * na0), bg = ScalarKernels.ToByte(ng0 * na0),
                         bb = ScalarKernels.ToByte(nb0 * na0), ba = ScalarKernels.ToByte(na0);
                    for (int x = 0; x < outW; x++, o += 4)
                    {
                        dst[o] = br; dst[o + 1] = bg; dst[o + 2] = bb; dst[o + 3] = ba;
                    }
                    continue;
                }
                int srcRowBase = (y - inY) * inW * 4;
                for (int x = 0; x < outW; x++, o += 4)
                {
                    int gx = outX + x;
                    float r = 0, g = 0, b = 0, a = 0;
                    if (gx >= inX && gx < inRight)
                    {
                        int so = srcRowBase + (gx - inX) * 4;
                        byte ba = src[so + 3];
                        if (ba != 0)
                        {
                            a = ba * K;
                            float invA = 1f / ba;
                            r = src[so] * invA;
                            g = src[so + 1] * invA;
                            b = src[so + 2] * invA;
                        }
                    }
                    float nr = Clamp01(m0 * r + m1 * g + m2 * b + m3 * a + m4);
                    float ng = Clamp01(m5 * r + m6 * g + m7 * b + m8 * a + m9);
                    float nb = Clamp01(m10 * r + m11 * g + m12 * b + m13 * a + m14);
                    float na = Clamp01(m15 * r + m16 * g + m17 * b + m18 * a + m19);
                    dst[o] = ScalarKernels.ToByte(nr * na);
                    dst[o + 1] = ScalarKernels.ToByte(ng * na);
                    dst[o + 2] = ScalarKernels.ToByte(nb * na);
                    dst[o + 3] = ScalarKernels.ToByte(na);
                }
            }
        }

        int stripes = (long)outW * outH >= 32768 && outH >= 8 ? EffectiveStripes(outH / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes, s => ProcessRows(s * outH / stripes, (s + 1) * outH / stripes));
        }
        else
        {
            ProcessRows(0, outH);
        }
    }

    void Downsample(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, int k)
    {
        // 纯整数精确 k×k 方块平均：(∑ byte + ⌊k²/2⌋) / k² 与浮点 (∑(byte/255) / k²) 再 ToByte 逐位等价，零浮点往返
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        int inX = inRect.X, inY = inRect.Y, inW = inRect.Width, inH = inRect.Height, inRight = inRect.Right;
        int kk = k * k;
        int half = kk >> 1;
        int shift = kk switch { 4 => 2, 16 => 4, 64 => 6, _ => 0 };

        void ProcessRows(int rStart, int rEnd)
        {
            fixed (byte* srcBase = src)
            fixed (byte* dstBase = dst)
            {
                int inStride = inW * 4;
                int outStride = outW * 4;
                for (int r = rStart; r < rEnd; r++)
                {
                    int j = outY + r;
                    int sy0 = j * k;
                    int sy1 = sy0 + k;
                    int cy0 = Math.Max(sy0, inY);
                    int cy1 = Math.Min(sy1, inY + inH);
                    byte* dRow = dstBase + r * outStride;
                    if (cy1 <= cy0)
                    {
                        new Span<byte>(dRow, outStride).Clear();
                        continue;
                    }
                    bool fullY = cy0 == sy0 && cy1 == sy1;
                    int i = 0;
                    // 左越界
                    int iInnerStart = Math.Max(0, (inX + k - 1) / k - outX);
                    if (inX < 0) iInnerStart = Math.Max(0, FilterPlan.CeilDiv(inX, k) - outX);
                    int iInnerEnd = Math.Min(outW, FilterPlan.FloorDiv(inRight, k) - outX);
                    if (iInnerEnd < iInnerStart) iInnerStart = iInnerEnd = 0;
                    for (; i < iInnerStart; i++)
                        DownsampleOne(srcBase, dRow + i * 4, (outX + i) * k, k, inX, inRight, inY, inStride, cy0, cy1, half, kk, shift);
                    if (fullY && shift != 0 && i < iInnerEnd)
                    {
                        byte* syBase = srcBase + (cy0 - inY) * inStride;
                        int xBase = (outX + i) * k - inX;
                        int step = k * 4;
                        byte* pCol = syBase + xBase * 4;
                        for (; i < iInnerEnd; i++, pCol += step)
                        {
                            int sr = 0, sg = 0, sb = 0, sa = 0;
                            byte* rowP = pCol;
                            for (int dy = 0; dy < k; dy++, rowP += inStride)
                            {
                                byte* p = rowP;
                                for (int dx = 0; dx < k; dx++, p += 4)
                                {
                                    sr += p[0]; sg += p[1]; sb += p[2]; sa += p[3];
                                }
                            }
                            byte* dp = dRow + i * 4;
                            dp[0] = (byte)((sr + half) >> shift);
                            dp[1] = (byte)((sg + half) >> shift);
                            dp[2] = (byte)((sb + half) >> shift);
                            dp[3] = (byte)((sa + half) >> shift);
                        }
                    }
                    for (; i < outW; i++)
                        DownsampleOne(srcBase, dRow + i * 4, (outX + i) * k, k, inX, inRight, inY, inStride, cy0, cy1, half, kk, shift);
                }
            }
        }

        int stripes = (long)outW * outH * kk >= 65536 && outH >= 4 ? EffectiveStripes(outH) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes, s => ProcessRows(s * outH / stripes, (s + 1) * outH / stripes));
        }
        else
        {
            ProcessRows(0, outH);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void DownsampleOne(byte* srcBase, byte* dp, int sx0, int k, int inX, int inRight, int inY, int inStride,
        int cy0, int cy1, int half, int kk, int shift)
    {
        int cx0 = Math.Max(sx0, inX);
        int cx1 = Math.Min(sx0 + k, inRight);
        if (cx1 <= cx0)
        {
            dp[0] = 0; dp[1] = 0; dp[2] = 0; dp[3] = 0;
            return;
        }
        int sr = 0, sg = 0, sb = 0, sa = 0;
        int xOff = (cx0 - inX) * 4;
        int xLen = cx1 - cx0;
        for (int sy = cy0; sy < cy1; sy++)
        {
            byte* p = srcBase + (sy - inY) * inStride + xOff;
            for (int x = 0; x < xLen; x++, p += 4)
            {
                sr += p[0]; sg += p[1]; sb += p[2]; sa += p[3];
            }
        }
        if (shift != 0)
        {
            dp[0] = (byte)((sr + half) >> shift);
            dp[1] = (byte)((sg + half) >> shift);
            dp[2] = (byte)((sb + half) >> shift);
            dp[3] = (byte)((sa + half) >> shift);
        }
        else
        {
            dp[0] = (byte)((sr + half) / kk);
            dp[1] = (byte)((sg + half) / kk);
            dp[2] = (byte)((sb + half) / kk);
            dp[3] = (byte)((sa + half) / kk);
        }
    }

    float[] _weightsScratch = Array.Empty<float>();

    void BlurX(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, float sigma, int radius)
    {
        if (_weightsScratch.Length <= radius) _weightsScratch = new float[Math.Max(radius + 1, 32)];
        var wArr = _weightsScratch;
        FilterPlan.FillWeights(sigma, radius, wArr, out float sum);
        float inv = 1 / sum;
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        // 每行先展开成浮点（含两侧 radius 个零），再卷积
        int span = outW + 2 * radius;

        void ProcessRows(int rStart, int rEnd, Vector4[] row)
        {
            fixed (float* wp = wArr)
            fixed (Vector4* rp = row)
            fixed (byte* dstBase = dst)
            {
                float w0 = wp[0];
                for (int r = rStart; r < rEnd; r++)
                {
                    LoadRow(src, inRect, outY + r, outX - radius, span, row);
                    byte* dp = dstBase + r * outW * 4;
                    Vector4* cp = rp + radius;
                    for (int x = 0; x < outW; x++, dp += 4, cp++)
                    {
                        var acc = Vector4.Zero;
                        for (int t = radius; t >= 1; t--) acc += wp[t] * (cp[-t] + cp[t]);
                        acc += w0 * cp[0];
                        WritePtr(dp, acc * inv);
                    }
                }
            }
        }

        int stripes = (long)outW * outH * (2 * radius + 1) >= 65536 && outH >= 8 ? EffectiveStripes(outH / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes,
                () =>
                {
                    if (!_blurXPool.TryTake(out var localRow) || localRow.Length < span)
                        localRow = new Vector4[Math.Max(span, 256)];
                    return localRow;
                },
                (s, _, localRow) =>
                {
                    ProcessRows(s * outH / stripes, (s + 1) * outH / stripes, localRow);
                    return localRow;
                },
                localRow => { if (localRow.Length <= MaxPooledRowVectors) _blurXPool.Add(localRow); });
        }
        else
        {
            ProcessRows(0, outH, Ensure(ref _rowA, span));
        }
    }

    void BlurY(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, float sigma, int radius)
    {
        if (_weightsScratch.Length <= radius) _weightsScratch = new float[Math.Max(radius + 1, 32)];
        var wArr = _weightsScratch;
        FilterPlan.FillWeights(sigma, radius, wArr, out float sum);
        float inv = 1 / sum;
        int width = outRect.Width;
        int height = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        // 输入行的环形缓冲：输出第 y 行读输入第 y − r … y + r 行；行指针在外层 y 循环外提，消除内层 x 循环的取模运算
        int window = 2 * radius + 1;

        void ProcessStripe(int rStart, int rEnd, Vector4[][] rows, Vector4[][] minusRows, Vector4[][] plusRows)
        {
            int y0 = outY + rStart;
            for (int i = 0; i < window - 1; i++)
                LoadRow(src, inRect, y0 - radius + i, outX, width, rows[i]);
            int nextSlot = window - 1;
            fixed (float* wp = wArr)
            fixed (byte* dstBase = dst)
            {
                float w0 = wp[0];
                for (int r = rStart; r < rEnd; r++)
                {
                    int y = outY + r;
                    LoadRow(src, inRect, y + radius, outX, width, rows[nextSlot]);
                    int centerSlot = nextSlot - radius;
                    if (centerSlot < 0) centerSlot += window;
                    var centerRow = rows[centerSlot];
                    for (int t = 1; t <= radius; t++)
                    {
                        int m = centerSlot - t;
                        if (m < 0) m += window;
                        int p = centerSlot + t;
                        if (p >= window) p -= window;
                        minusRows[t] = rows[m];
                        plusRows[t] = rows[p];
                    }
                    byte* dp = dstBase + r * width * 4;
                    fixed (Vector4* centerPtr = centerRow)
                    {
                        for (int x = 0; x < width; x++, dp += 4)
                        {
                            var acc = Vector4.Zero;
                            for (int t = radius; t >= 1; t--)
                            {
                                ref var mr = ref MemoryMarshal.GetArrayDataReference(minusRows[t]);
                                ref var pr = ref MemoryMarshal.GetArrayDataReference(plusRows[t]);
                                acc += wp[t] * (Unsafe.Add(ref mr, x) + Unsafe.Add(ref pr, x));
                            }
                            acc += w0 * centerPtr[x];
                            WritePtr(dp, acc * inv);
                        }
                    }
                    if (++nextSlot == window) nextSlot = 0;
                }
            }
        }

        int stripes = (long)width * height * window >= 65536 && height >= 8 ? EffectiveStripes(height / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes,
                () =>
                {
                    if (!_blurYPool.TryTake(out var sc)) sc = new BlurYScratch();
                    sc.Ensure(window, radius, width);
                    return sc;
                },
                (s, _, sc) =>
                {
                    ProcessStripe(s * height / stripes, (s + 1) * height / stripes, sc.Rows, sc.MinusRows, sc.PlusRows);
                    return sc;
                },
                sc => { if (sc.CapacityVectors <= MaxPooledBlurYVectors) _blurYPool.Add(sc); });
        }
        else
        {
            if (_rows is null || _rows.Length < window) _rows = new Vector4[window][];
            for (int i = 0; i < window; i++)
                if (_rows[i] is null || _rows[i].Length < width) _rows[i] = new Vector4[Math.Max(width, 16)];
            if (_blurMinusRows is null || _blurMinusRows.Length <= radius) _blurMinusRows = new Vector4[radius + 1][];
            if (_blurPlusRows is null || _blurPlusRows.Length <= radius) _blurPlusRows = new Vector4[radius + 1][];
            ProcessStripe(0, height, _rows, _blurMinusRows, _blurPlusRows);
        }
    }

    Vector4[][]? _rows;
    Vector4[][]? _blurMinusRows;
    Vector4[][]? _blurPlusRows;

    void Upsample(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, int k)
    {
        float invK = 1f / k;
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        int inX = inRect.X, inY = inRect.Y, inW = inRect.Width, inH = inRect.Height;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector4 SampleByte(byte[] buf, int x, int y, int rx, int ry, int rw, int rh)
        {
            int lx = x - rx, ly = y - ry;
            if ((uint)lx >= (uint)rw || (uint)ly >= (uint)rh) return Vector4.Zero;
            int p = (ly * rw + lx) * 4;
            return new Vector4(buf[p], buf[p + 1], buf[p + 2], buf[p + 3]);
        }

        void ProcessRows(int rStart, int rEnd)
        {
            for (int r = rStart; r < rEnd; r++)
            {
                int y = outY + r;
                float v = (y + 0.5f) * invK - 0.5f;
                float fy = MathF.Floor(v);
                int j0 = (int)fy;
                float ty = v - fy;
                int o = r * outW * 4;
                bool yIn = (uint)(j0 - inY) < (uint)inH && (uint)(j0 + 1 - inY) < (uint)inH;
                int row0 = (j0 - inY) * inW * 4;
                int row1 = (j0 + 1 - inY) * inW * 4;
                for (int x = 0; x < outW; x++, o += 4)
                {
                    float u = (outX + x + 0.5f) * invK - 0.5f;
                    float fx = MathF.Floor(u);
                    int i0 = (int)fx;
                    float tx = u - fx;
                    Vector4 c00, c10, c01, c11;
                    int lx = i0 - inX;
                    if (yIn && (uint)lx < (uint)(inW - 1))
                    {
                        int p0 = row0 + lx * 4;
                        int p1 = row1 + lx * 4;
                        c00 = new Vector4(src[p0], src[p0 + 1], src[p0 + 2], src[p0 + 3]);
                        c10 = new Vector4(src[p0 + 4], src[p0 + 5], src[p0 + 6], src[p0 + 7]);
                        c01 = new Vector4(src[p1], src[p1 + 1], src[p1 + 2], src[p1 + 3]);
                        c11 = new Vector4(src[p1 + 4], src[p1 + 5], src[p1 + 6], src[p1 + 7]);
                    }
                    else
                    {
                        c00 = SampleByte(src, i0, j0, inX, inY, inW, inH);
                        c10 = SampleByte(src, i0 + 1, j0, inX, inY, inW, inH);
                        c01 = SampleByte(src, i0, j0 + 1, inX, inY, inW, inH);
                        c11 = SampleByte(src, i0 + 1, j0 + 1, inX, inY, inW, inH);
                    }
                    var top = c00 + (c10 - c00) * tx;
                    var bottom = c01 + (c11 - c01) * tx;
                    var res = top + (bottom - top) * ty;
                    dst[o] = (byte)(res.X + 0.5f);
                    dst[o + 1] = (byte)(res.Y + 0.5f);
                    dst[o + 2] = (byte)(res.Z + 0.5f);
                    dst[o + 3] = (byte)(res.W + 0.5f);
                }
            }
        }

        int stripes = (long)outW * outH >= 32768 && outH >= 8 ? EffectiveStripes(outH / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes, s => ProcessRows(s * outH / stripes, (s + 1) * outH / stripes));
        }
        else
        {
            ProcessRows(0, outH);
        }
    }

    void DropShadow(byte[] src, PixelRect inRect, byte[] shadow, PixelRect shadowRect, byte[] dst, PixelRect outRect,
        Vector4 color, int dx, int dy)
    {
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;

        void ProcessRows(int rStart, int rEnd, Vector4[] a, Vector4[] s)
        {
            for (int r = rStart; r < rEnd; r++)
            {
                int y = outY + r;
                LoadRow(src, inRect, y, outX, outW, a);
                LoadRow(shadow, shadowRect, y - dy, outX - dx, outW, s);
                int o = r * outW * 4;
                for (int x = 0; x < outW; x++, o += 4)
                {
                    var c = a[x];
                    Write(dst, o, c + color * (s[x].W * (1 - c.W)));
                }
            }
        }

        int stripes = (long)outW * outH >= 32768 && outH >= 8 ? EffectiveStripes(outH / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes,
                () =>
                {
                    if (!_dropShadowPool.TryTake(out var sc)) sc = new DropShadowScratch();
                    Ensure(ref sc.A, outW);
                    Ensure(ref sc.S, outW);
                    return sc;
                },
                (st, _, sc) =>
                {
                    ProcessRows(st * outH / stripes, (st + 1) * outH / stripes, sc.A, sc.S);
                    return sc;
                },
                sc => { if (sc.A.Length <= MaxPooledRowVectors && sc.S.Length <= MaxPooledRowVectors) _dropShadowPool.Add(sc); });
        }
        else
        {
            ProcessRows(0, outH, Ensure(ref _rowA, outW), Ensure(ref _rowB, outW));
        }
    }

    // ---------------------------------------------------------------- 液态玻璃

    /// <summary>
    /// 液态玻璃步（与着色器 glassPass 逐句相同，见 <see cref="GlassMath"/>）：形状之外原样复制；形状之内按距离场位移双线性采样
    /// （坐标钳制在输入范围内，屏幕边缘不会出现黑边），色散时 R、G、B 分别采样，再叠加高光。
    /// <para>
    /// 只有边缘带（s &lt; 弧面宽度的折射区、s &lt; 带宽的高光区）需要计算：带外透镜剖面 f(1) = 0、高光衰减为 0，
    /// 结果恰好是原纹素，因此形状之外与平坦区都直接拷贝字节（与逐像素计算逐位相同；字节 → 浮点 → 字节的往返无损）。
    /// 大面积玻璃的绝大多数像素落在平坦区。
    /// </para>
    /// </summary>
    void Glass(byte[] src, PixelRect inRect, byte[] dst, PixelRect outRect, float[] prm)
    {
        int outW = outRect.Width, outH = outRect.Height;
        int outX = outRect.X, outY = outRect.Y;
        int inX = inRect.X, inY = inRect.Y, inW = inRect.Width, inH = inRect.Height;
        float i11 = prm[GlassMath.InvM11], i12 = prm[GlassMath.InvM12], i21 = prm[GlassMath.InvM21], i22 = prm[GlassMath.InvM22];
        float i31 = prm[GlassMath.InvM31], i32 = prm[GlassMath.InvM32];
        float f11 = prm[GlassMath.ForwardM11], f12 = prm[GlassMath.ForwardM12], f21 = prm[GlassMath.ForwardM21], f22 = prm[GlassMath.ForwardM22];
        float bezel = prm[GlassMath.Bezel], disp = prm[GlassMath.Displacement], k = prm[GlassMath.Dispersion];
        float specI = prm[GlassMath.SpecularIntensity], specW = prm[GlassMath.SpecularWidth];
        float kr = 1f - k, kb = 1f + k;
        // 带宽为 0 表示该效果不存在：s < 0 的像素已在前面分流，s < 0 恒不成立
        float refractBand = bezel > 0f && disp != 0f ? bezel : 0f;
        float specularBand = specI > 0f && specW > 0f ? specW : 0f;
        var shape = new GlassMath.Shape(prm);
        float lx = prm[GlassMath.LightX], ly = prm[GlassMath.LightY];

        long pixelCount = (long)outW * outH;
        var flat = pixelCount >= 65536 && i12 == 0f && i21 == 0f
            ? shape.FlatInterior(outRect.Intersect(inRect), MathF.Max(refractBand, specularBand), i11, i22, i31, i32)
            : default;
        int flatStart = flat.X - outX, flatEnd = flat.Right - outX;
        int flatBytes = flat.Width * 4;

        void ProcessRows(int rStart, int rEnd)
        {
            for (int r = rStart; r < rEnd; r++)
            {
                int y = outY + r;
                if ((uint)(y - flat.Y) < (uint)flat.Height)
                {
                    ProcessRange(r, 0, flatStart);
                    // 只拷输入输出重叠的原纹素，不做坐标变换或距离场计算。
                    src.AsSpan(((y - inY) * inW + (flat.X - inX)) * 4, flatBytes)
                        .CopyTo(dst.AsSpan((r * outW + flatStart) * 4, flatBytes));
                    ProcessRange(r, flatEnd, outW);
                }
                else
                {
                    ProcessRange(r, 0, outW);
                }
            }
        }

        void ProcessRange(int r, int start, int end)
        {
            int y = outY + r, ly0 = y - inY;
            bool rowIn = (uint)ly0 < (uint)inH;
            float py = y + 0.5f;
            // 只把乘积提到行外：加法仍按 (px·i11 + py·i21) + i31 的顺序，与着色器舍入一致。
            float pyI21 = py * i21, pyI22 = py * i22;
            int o = (r * outW + start) * 4;
            for (int x = start; x < end; x++, o += 4)
            {
                int gx = outX + x;
                float px = gx + 0.5f;
                float ux = px * i11 + pyI21 + i31;
                float uy = px * i12 + pyI22 + i32;
                GlassMath.Sdf(shape, ux, uy, out float s, out float nx, out float ny);
                bool inBezel = s < refractBand;
                bool inBand = s < specularBand;
                if (s < 0f || (!inBezel && !inBand))
                {
                    // 形状之外 / 平坦区：原纹素（范围外为透明黑）
                    int lx0 = gx - inX;
                    if (rowIn && (uint)lx0 < (uint)inW)
                        Unsafe.WriteUnaligned(ref dst[o], Unsafe.ReadUnaligned<uint>(ref src[(ly0 * inW + lx0) * 4]));
                    else
                        Unsafe.WriteUnaligned(ref dst[o], 0u);
                    continue;
                }
                Vector4 c;
                if (inBezel)
                {
                    float m = disp * GlassMath.LensProfile(s / bezel);
                    float dlx = nx * m, dly = ny * m;
                    float ddx = dlx * f11 + dly * f21;
                    float ddy = dlx * f12 + dly * f22;
                    float bx = px - inX - 0.5f, by = py - inY - 0.5f;
                    var cg = Bilinear(src, bx + ddx, by + ddy, inW, inH);
                    if (k > 0f)
                    {
                        var cr = Bilinear(src, bx + ddx * kr, by + ddy * kr, inW, inH);
                        var cb = Bilinear(src, bx + ddx * kb, by + ddy * kb, inW, inH);
                        c = new Vector4(cr.X, cg.Y, cb.Z, MathF.Max(MathF.Max(cr.W, cg.W), cb.W));
                    }
                    else
                    {
                        c = cg;
                    }
                }
                else
                {
                    c = Fetch(src, gx - inX, ly0, inW, inH);
                }
                if (inBand)
                {
                    float h = GlassMath.Specular(specI, specW, s, nx, ny, lx, ly);
                    c = new Vector4(c.X + (c.W - c.X) * h, c.Y + (c.W - c.Y) * h, c.Z + (c.W - c.Z) * h, c.W);
                }
                Write(dst, o, c);
            }
        }

        int stripes = pixelCount - (long)flat.Width * flat.Height >= 16384 && outH >= 8 ? EffectiveStripes(outH / 4) : 1;
        if (stripes > 1)
        {
            Parallel.For(0, stripes, s => ProcessRows(s * outH / stripes, (s + 1) * outH / stripes));
        }
        else
        {
            ProcessRows(0, outH);
        }
    }

    /// <summary>整数纹素（范围外为透明黑），通道 = 字节 × 1/255。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector4 Fetch(byte[] buf, int lx, int ly, int w, int h)
    {
        if ((uint)lx >= (uint)w || (uint)ly >= (uint)h) return Vector4.Zero;
        int p = (ly * w + lx) * 4;
        return new Vector4(buf[p] * K, buf[p + 1] * K, buf[p + 2] * K, buf[p + 3] * K);
    }

    /// <summary>
    /// 双线性采样：(u, v) 是纹素坐标（纹素中心在整数），先钳制到 [0, w − 1] × [0, h − 1]，再按 ⌊u⌋、⌊v⌋ 与右 / 下邻（同样钳制）插值。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector4 Bilinear(byte[] buf, float u, float v, int w, int h)
    {
        if (w <= 0 || h <= 0) return Vector4.Zero;
        u = MathF.Min(MathF.Max(u, 0f), w - 1);
        v = MathF.Min(MathF.Max(v, 0f), h - 1);
        float fu = MathF.Floor(u), fv = MathF.Floor(v);
        int i0 = (int)fu, j0 = (int)fv;
        float tx = u - fu, ty = v - fv;
        // 直边的折射通常只沿一个轴位移；整数坐标的邻点权重为 0，不读取它的纹素。
        int i1 = Math.Min(i0 + 1, w - 1);
        var top = Fetch(buf, i0, j0, w, h);
        if (tx != 0f) top += (Fetch(buf, i1, j0, w, h) - top) * tx;
        if (ty == 0f) return top;
        int j1 = Math.Min(j0 + 1, h - 1);
        var bottom = Fetch(buf, i0, j1, w, h);
        if (tx != 0f) bottom += (Fetch(buf, i1, j1, w, h) - bottom) * tx;
        return top + (bottom - top) * ty;
    }
}
