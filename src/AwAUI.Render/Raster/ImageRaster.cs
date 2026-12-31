using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// <see cref="DrawOp.DrawImage"/> 的采样计划，两个后端共用（design/03「图片」）：
/// 设备像素 → 纹素坐标的仿射映射、mip 级别、源矩形的钳制范围，以及盒式预滤波的 mip 级别构造。
/// <para>
/// 语义（软件后端是参考实现，GPU 着色器逐条照搬）：设备像素中心 p 映射到纹素坐标 (u, v)。
/// 最近：取纹素 ⌊u⌋, ⌊v⌋；双线性：纹素中心在 i + 0.5，取 ⌊u − 0.5⌋ 与其右侧纹素按小数部分插值（预乘颜色）。
/// 两种方式的纹素下标都钳制到 <see cref="ImagePlan.ClampRect"/>（源矩形向外取整后与位图求交）：源矩形之外的像素不会渗入。
/// 双线性在缩小超过 √2 倍时改在第 L 级（L = round(log2 ρ)）上采样：第 L 级由裁剪区域（而不是整张位图）构造，所以同样不渗入。
/// 每个像素直接由绝对设备坐标求值（不逐像素累加），结果与裁剪区和行起点无关。
/// </para>
/// </summary>
internal readonly struct ImagePlan
{
    /// <summary>mip 级别上限（2^15 = 32768 倍缩小）。</summary>
    public const int MaxLevel = 15;

    public ImagePlan(Matrix3x2 deviceToTexel, int level, PixelRect crop, PixelRect clampRect, ImageSampling sampling)
    {
        DeviceToTexel = deviceToTexel;
        Level = level;
        Crop = crop;
        ClampRect = clampRect;
        Sampling = sampling;
    }

    /// <summary>设备像素坐标 → 采样纹理（第 0 级为整张位图，第 L ≥ 1 级为 <see cref="Crop"/> 的 mip）中的纹素坐标。</summary>
    public Matrix3x2 DeviceToTexel { get; }

    /// <summary>mip 级别；0 表示直接采样位图。</summary>
    public int Level { get; }

    /// <summary>源矩形向外取整、与位图求交后的纹素区域（位图坐标）。</summary>
    public PixelRect Crop { get; }

    /// <summary>纹素下标的钳制范围（采样纹理的坐标；第 0 级为 <see cref="Crop"/>，第 L 级为 mip 的整个范围）。</summary>
    public PixelRect ClampRect { get; }

    public ImageSampling Sampling { get; }

    /// <summary>
    /// 为一条命令制定采样计划。命令无效（非有限、空矩形、不透明度不在 (0, 1]、变换不可逆）时返回 false。
    /// <paramref name="minLevel"/> 让调用方强制更高的级别（GPU 纹理超过尺寸上限时），<paramref name="maxLevel"/> 限制级别
    /// （软件后端本帧新构造的 mip 超出字节上限时改为 0：直接采样位图，不预滤波）。
    /// </summary>
    public static bool TryCreate(in DrawImageCmd c, int imageWidth, int imageHeight, in Matrix3x2 ctm, int minLevel, out ImagePlan plan,
        int maxLevel = MaxLevel)
    {
        plan = default;
        if (!IsValid(c) || imageWidth <= 0 || imageHeight <= 0) return false;
        var src = c.Src.Intersect(new Rect(0, 0, imageWidth, imageHeight));
        if (src.IsEmpty) return false;
        var crop = PixelRect.RoundOut(src).Intersect(new PixelRect(0, 0, imageWidth, imageHeight));
        if (crop.IsEmpty) return false;
        if (!Matrix3x2.Invert(ctm, out var inverse)) return false;
        // 局部 → 纹素：(l − dst.xy) · (src.size / dst.size) + src.xy
        float kx = c.Src.Width / c.Dst.Width, ky = c.Src.Height / c.Dst.Height;
        var localToImage = new Matrix3x2(kx, 0, 0, ky, c.Src.X - c.Dst.X * kx, c.Src.Y - c.Dst.Y * ky);
        var deviceToImage = inverse * localToImage;
        if (!IsFinite(deviceToImage)) return false;

        var sampling = c.Sampling == ImageSampling.Nearest ? ImageSampling.Nearest : ImageSampling.Linear;
        int level = sampling == ImageSampling.Linear ? LevelFor(deviceToImage) : 0;
        level = Math.Min(Math.Max(level, minLevel), maxLevel);
        // 级别不必超过让裁剪区缩成 1 个纹素所需的级别
        level = Math.Min(level, CeilLog2(Math.Max(crop.Width, crop.Height)));
        if (level == 0)
        {
            plan = new ImagePlan(deviceToImage, 0, crop, crop, sampling);
            return true;
        }
        float inv = 1f / (1 << level);
        var toLevel = deviceToImage * new Matrix3x2(inv, 0, 0, inv, -crop.X * inv, -crop.Y * inv);
        LevelSize(crop, level, out int lw, out int lh);
        plan = new ImagePlan(toLevel, level, crop, new PixelRect(0, 0, lw, lh), sampling);
        return true;
    }

    /// <summary>录制器保证的不变量（这里按不可信输入重新检查）。</summary>
    public static bool IsValid(in DrawImageCmd c) =>
        c.Src.IsFinite && c.Dst.IsFinite && !c.Src.IsEmpty && !c.Dst.IsEmpty && c.Opacity > 0 && c.Opacity <= 1;

    /// <summary>ρ = 每个设备像素对应的纹素数（两个方向中较大的）；ρ ≥ √2 时 L = round(log2 ρ)。</summary>
    public static int LevelFor(in Matrix3x2 deviceToImage)
    {
        double dx = Math.Sqrt((double)deviceToImage.M11 * deviceToImage.M11 + (double)deviceToImage.M12 * deviceToImage.M12);
        double dy = Math.Sqrt((double)deviceToImage.M21 * deviceToImage.M21 + (double)deviceToImage.M22 * deviceToImage.M22);
        double rho = Math.Max(dx, dy);
        if (!(rho >= 1.41421356)) return 0;
        double l = Math.Floor(Math.Log(rho, 2) + 0.5);
        return l >= MaxLevel ? MaxLevel : (int)l;
    }

    static int CeilLog2(int v)
    {
        int l = 0;
        while (l < MaxLevel && (1 << l) < v) l++;
        return l;
    }

    public static void LevelSize(PixelRect crop, int level, out int width, out int height)
    {
        int block = 1 << level;
        width = (crop.Width + block - 1) / block;
        height = (crop.Height + block - 1) / block;
    }

    static bool IsFinite(in Matrix3x2 m) =>
        IsFinite(m.M11) && IsFinite(m.M12) && IsFinite(m.M21) && IsFinite(m.M22) && IsFinite(m.M31) && IsFinite(m.M32);

    static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>
    /// 构造 <paramref name="crop"/> 的第 <paramref name="level"/> 级（预乘 RGBA，行紧密排列）：每个纹素是 2^L × 2^L 块（与裁剪区求交）
    /// 各通道的平均值（整数求和、四舍五入），直接从第 0 级求得。耗时与裁剪区面积成正比，调用方把它计入每帧工作量。
    /// </summary>
    public static unsafe byte[] BuildLevel(Bitmap image, PixelRect crop, int level, out int width, out int height)
    {
        LevelSize(crop, level, out width, out height);
        var result = new byte[checked(width * height * 4)];
        int block = 1 << level;
        bool bgra = image.Format == PixelFormat.Bgra8888;
        var sums = new long[width * 4];
        var counts = new int[width];
        byte* basePtr = (byte*)image.Address;
        for (int ly = 0; ly < height; ly++)
        {
            Array.Clear(sums, 0, sums.Length);
            Array.Clear(counts, 0, counts.Length);
            int y0 = crop.Y + ly * block, y1 = Math.Min(crop.Bottom, y0 + block);
            for (int y = y0; y < y1; y++)
            {
                byte* row = basePtr + (long)y * image.RowBytes;
                for (int x = crop.X; x < crop.Right; x++)
                {
                    int lx = (x - crop.X) >> level;
                    byte* p = row + x * 4;
                    int o = lx * 4;
                    sums[o] += p[0]; sums[o + 1] += p[1]; sums[o + 2] += p[2]; sums[o + 3] += p[3];
                    counts[lx]++;
                }
            }
            int d = ly * width * 4;
            for (int lx = 0; lx < width; lx++)
            {
                long n = counts[lx];
                int o = lx * 4;
                if (n == 0) { d += 4; continue; }
                byte c0 = (byte)((sums[o] + n / 2) / n), c1 = (byte)((sums[o + 1] + n / 2) / n);
                byte c2 = (byte)((sums[o + 2] + n / 2) / n), c3 = (byte)((sums[o + 3] + n / 2) / n);
                if (bgra) (c0, c2) = (c2, c0);
                result[d] = c0; result[d + 1] = c1; result[d + 2] = c2; result[d + 3] = c3;
                d += 4;
            }
        }
        GC.KeepAlive(image);
        return result;
    }
}

/// <summary>按（位图对象，内容版本，裁剪区，级别）做键的图像派生数据（mip 级别、GPU 纹理）。</summary>
internal readonly struct ImageKey : IEquatable<ImageKey>
{
    public ImageKey(Bitmap bitmap, long version, PixelRect region, int level)
    {
        Bitmap = bitmap; Version = version; Region = region; Level = level;
    }

    public Bitmap Bitmap { get; }
    public long Version { get; }
    public PixelRect Region { get; }
    public int Level { get; }

    public bool Equals(ImageKey o) =>
        ReferenceEquals(Bitmap, o.Bitmap) && Version == o.Version && Region == o.Region && Level == o.Level;

    public override bool Equals(object? obj) => obj is ImageKey k && Equals(k);

    public override int GetHashCode() =>
        HashCodeCompat.Combine(HashCodeCompat.Combine(KeyHash.Seed, RuntimeHelpers.GetHashCode(Bitmap)), Version.GetHashCode(), Region.GetHashCode(), Level);
}

/// <summary>
/// 按字节预算淘汰（LRU）的图像缓存。<see cref="TryGet"/> 与 <see cref="Add"/> 记下本帧用过的条目：<see cref="Add"/> 只淘汰不在本帧用过的条目，
/// 所以一帧需要的全部条目可以暂时超出预算（调用方另有每帧上限），下一帧开始时再收缩。条目引用位图对象（因此也让它的像素保持存活）：
/// 已释放的位图、内容版本已改变的旧条目，以及 <see cref="MaxIdleFrames"/> 帧没有用过的条目在 <see cref="BeginFrame"/> 时丢弃。
/// </summary>
internal sealed class ImageLruCache<T> where T : class
{
    class KeyNode : IEquatable<KeyNode>
    {
        public ImageKey Key;

        public bool Equals(KeyNode? other) => other is not null && Key.Equals(other.Key);

        public override bool Equals(object? obj) => obj is KeyNode other && Key.Equals(other.Key);

        public override int GetHashCode() => Key.GetHashCode();
    }

    sealed class Entry : KeyNode
    {
        public T Value = null!;
        public long Bytes;
        public long Frame;
        public Entry? Prev, Next;
    }

    readonly Dictionary<KeyNode, Entry> _map = new();
    readonly KeyNode _probe = new();
    readonly Action<T>? _dispose;
    Entry? _head, _tail;
    long _frame;

    public ImageLruCache(long budgetBytes, Action<T>? dispose = null)
    {
        BudgetBytes = budgetBytes;
        _dispose = dispose;
    }

    /// <summary>条目连续这么多帧（渲染过的帧）没有用到就丢弃，不再让已经不显示的位图常驻内存。</summary>
    public const long MaxIdleFrames = 300;

    /// <summary>条目数上限（小图的 mip 只有几个字节，只按字节计不能限制条目数与每帧扫描的代价）。</summary>
    public const int MaxEntries = 4096;

    public long BudgetBytes { get; private set; }
    public long Bytes { get; private set; }
    public int Count => _map.Count;

    /// <summary>动态调整缓存字节预算，并立即按新预算淘汰非当前帧条目。</summary>
    public void SetBudgetBytes(long budgetBytes)
    {
        if (budgetBytes <= 0) throw new ArgumentOutOfRangeException(nameof(budgetBytes));
        BudgetBytes = budgetBytes;
        Shrink(BudgetBytes);
    }

    /// <summary>构造过的条目数（诊断与测试）。</summary>
    public long Builds { get; private set; }

    /// <param name="retainSince">上一次整帧的帧号：之后的局部帧只重放受损区域，从那一帧起用过的条目仍在画面上，不算闲置。</param>
    public void BeginFrame(long frame, long retainSince = long.MaxValue)
    {
        _frame = frame;
        // 丢弃已释放的位图与被新版本取代的条目（动画图片每帧换版本）
        for (var e = _tail; e is not null;)
        {
            var prev = e.Prev;
            bool idle = e.Frame < retainSince && frame - e.Frame > MaxIdleFrames;
            if (e.Key.Bitmap.IsDisposed || e.Key.Bitmap.Version != e.Key.Version || idle) Remove(e);
            e = prev;
        }
        Shrink(BudgetBytes);
    }

    public bool TryGet(in ImageKey key, out T value)
    {
        _probe.Key = key;
        if (_map.TryGetValue(_probe, out var e))
        {
            _probe.Key = default;
            e.Frame = _frame;
            MoveToFront(e);
            value = e.Value;
            return true;
        }
        _probe.Key = default;
        value = null!;
        return false;
    }

    public void Add(in ImageKey key, T value, long bytes)
    {
        _probe.Key = key;
        if (_map.TryGetValue(_probe, out var old)) Remove(old);
        _probe.Key = default;
        Shrink(Math.Max(0, BudgetBytes - bytes));
        var e = new Entry { Key = key, Value = value, Bytes = bytes, Frame = _frame };
        _map[e] = e;
        Bytes += bytes;
        Builds++;
        MoveToFront(e);
    }

    /// <summary>从最久未用的开始淘汰，直到不超过 <paramref name="target"/> 字节；本帧用过的条目保留。</summary>
    void Shrink(long target)
    {
        for (var e = _tail; e is not null && (Bytes > target || _map.Count >= MaxEntries);)
        {
            var prev = e.Prev;
            if (e.Frame != _frame) Remove(e);
            e = prev;
        }
    }

    /// <summary>回收已释放、版本失效或超过 <paramref name="minIdleFrames"/> 帧未使用的空闲条目。</summary>
    public void TrimIdle(long minIdleFrames = 4)
    {
        for (var e = _tail; e is not null;)
        {
            var prev = e.Prev;
            if (e.Key.Bitmap.IsDisposed || e.Key.Bitmap.Version != e.Key.Version || _frame - e.Frame >= minIdleFrames)
                Remove(e);
            e = prev;
        }
    }

    public void Clear()
    {
        for (var e = _head; e is not null; e = e.Next) _dispose?.Invoke(e.Value);
        _map.Clear();
        _head = _tail = null;
        Bytes = 0;
    }

    void Remove(Entry e)
    {
        Unlink(e);
        _map.Remove(e);
        Bytes -= e.Bytes;
        _dispose?.Invoke(e.Value);
    }

    void MoveToFront(Entry e)
    {
        if (_head == e) return;
        Unlink(e);
        e.Next = _head;
        if (_head is not null) _head.Prev = e;
        _head = e;
        _tail ??= e;
    }

    void Unlink(Entry e)
    {
        if (e.Prev is not null) e.Prev.Next = e.Next; else if (_head == e) _head = e.Next;
        if (e.Next is not null) e.Next.Prev = e.Prev; else if (_tail == e) _tail = e.Prev;
        e.Prev = e.Next = null;
    }
}

/// <summary>CPU 上的一个 mip 级别（预乘 RGBA）。</summary>
internal sealed class ImageLevel
{
    public ImageLevel(byte[] pixels, int width, int height)
    {
        Pixels = pixels; Width = width; Height = height;
    }

    public byte[] Pixels { get; }
    public int Width { get; }
    public int Height { get; }
}

/// <summary>
/// 位图采样着色器（软件后端），语义见 <see cref="ImagePlan"/>。每个像素由绝对设备坐标直接求纹素坐标，所以与行起点、裁剪区无关。
/// 颜色乘以不透明度。
/// <para>
/// 缩放 + 平移下的双线性采样按行处理：列下标与小数部分每次绘制只算一次；水平插值只与（源行，设备列）有关，
/// 结果按源行保留两行，放大时相邻设备行直接复用。逐元素的浮点运算与 <see cref="ShadeGeneral"/> 完全相同，输出逐位一致。
/// </para>
/// </summary>
internal sealed unsafe class ImageShader : Shader
{
    const float ToFloat = 1 / 255f;

    Bitmap? _bitmap;
    ImageLevel? _level;
    Matrix3x2 _map;
    int _x0, _y0, _x1, _y1;
    bool _nearest;
    float _opacity;

    bool _rows;                 // 可以按行处理（轴对齐、双线性、有硬件 SIMD）
    bool _copy;                 // 纹素与设备像素一一对应：不经插值，直接合成源行
    int _shiftX, _shiftY;       // _copy：设备像素 + 偏移 = 纹素
    int _left, _width;          // 列表覆盖的设备列
    int _pair0, _pair1;         // 其中左右纹素相邻（没有被钳制）的连续区间：一次读两个纹素
    int[] _column = Array.Empty<int>();
    float[] _fraction = Array.Empty<float>();
    Vector4[] _rowA = Array.Empty<Vector4>(), _rowB = Array.Empty<Vector4>();
    int _rowAY, _rowBY;

    public ImageShader() { }

    public ImageShader(in ImagePlan plan, Bitmap bitmap, ImageLevel? level, float opacity) =>
        Reset(in plan, bitmap, level, opacity, default);

    /// <param name="area">轴对齐绘制的设备范围（已与裁剪求交）；其他变换传空矩形。</param>
    public void Reset(in ImagePlan plan, Bitmap bitmap, ImageLevel? level, float opacity, PixelRect area)
    {
        _bitmap = level is null ? bitmap : null;
        _level = level;
        _map = plan.DeviceToTexel;
        var r = plan.ClampRect;
        _x0 = r.X; _y0 = r.Y; _x1 = r.Right - 1; _y1 = r.Bottom - 1;
        _nearest = plan.Sampling == ImageSampling.Nearest;
        _opacity = opacity;
        // 强制标量档时走逐像素实现：档位一致性测试因此直接对照两种算法
        _rows = !_nearest && Vector128.IsHardwareAccelerated && Kernels.Active != SimdTier.Scalar && !area.IsEmpty && _map.M12 == 0 && _map.M21 == 0;
        _copy = false;
        if (_rows) PrepareColumns(area);
    }

    public void Clear()
    {
        _bitmap = null;
        _level = null;
    }

    /// <summary>可以用 <see cref="ShadeOver"/> 直接合成到目标行（轴对齐按行缓存或任意仿射旋转直通）。</summary>
    public bool CanShadeOver => _rows || (!_nearest && Vector128.IsHardwareAccelerated && Kernels.Active != SimdTier.Scalar);

    void PrepareColumns(PixelRect area)
    {
        int n = area.Width;
        _left = area.X; _width = n;
        _rowAY = _rowBY = int.MinValue;
        const float limit = 1 << 20;   // 坐标 + 0.5 在此范围内精确
        if (_map.M11 == 1f && _map.M22 == 1f
            && MathF.Abs(_map.M31) < limit && MathF.Abs(_map.M32) < limit && MathF.Abs(area.X) < limit && MathF.Abs(area.Right) < limit
            && MathF.Floor(_map.M31) == _map.M31 && MathF.Floor(_map.M32) == _map.M32)
        {
            _shiftX = (int)_map.M31; _shiftY = (int)_map.M32;
            if (area.X + _shiftX >= _x0 && area.Right - 1 + _shiftX <= _x1) { _copy = true; return; }
        }
        if (_column.Length < n) { _column = new int[Math.Max(n, 256)]; _fraction = new float[_column.Length]; _rowA = new Vector4[_column.Length]; _rowB = new Vector4[_column.Length]; }
        int pair0 = n, pair1 = 0;
        for (int i = 0; i < n; i++)
        {
            float fu = (area.X + i + 0.5f) * _map.M11 + _map.M31 - 0.5f;
            float iu = MathF.Floor(fu), tu = fu - iu;
            if (!(tu >= 0 && tu <= 1)) tu = 0;
            int xa = ClampIndex(iu, _x0, _x1), xb = ClampIndex(iu + 1, _x0, _x1);
            _column[i] = xa; _fraction[i] = tu;
            if (xb != xa) { if (i < pair0) pair0 = i; pair1 = i + 1; }
        }
        _pair0 = Math.Min(pair0, pair1); _pair1 = pair1;
    }

    byte* Source(byte* levelPtr, out int rowBytes, out bool bgra)
    {
        if (_level is not null) { rowBytes = _level.Width * 4; bgra = false; return levelPtr; }
        rowBytes = _bitmap!.RowBytes; bgra = _bitmap.Format == PixelFormat.Bgra8888;
        return (byte*)_bitmap.Address;
    }

    public override void Shade(int x, int y, Span<Vector4> destination)
    {
        if (!_rows || _copy || x < _left || x + destination.Length > _left + _width) { ShadeGeneral(x, y, destination); return; }
        fixed (byte* levelPtr = _level?.Pixels)
        fixed (Vector4* d = destination)
        {
            byte* basePtr = Source(levelPtr, out int rowBytes, out bool bgra);
            float tv = PrepareRows(basePtr, rowBytes, y);
            fixed (Vector4* pa = _rowA, pb = _rowB)
            {
                Vector4* a = pa + (x - _left), b = pb + (x - _left);
                var scale = Vector128.Create(ToFloat * _opacity);
                var t = Vector128.Create(tv);
                for (int i = 0; i < destination.Length; i++)
                {
                    var c = a[i].AsVector128();
                    if (tv != 0) c += (b[i].AsVector128() - c) * t;
                    c *= scale;
                    if (bgra) c = Vector128.Shuffle(c, Vector128.Create(2, 1, 0, 3));
                    d[i] = c.AsVector4();
                }
            }
        }
        GC.KeepAlive(_bitmap);
    }

    /// <summary>
    /// 覆盖率 1 的 SrcOver，直接写目标字节：与 <see cref="Shade"/> 后再经 <see cref="Blender.BlendRow"/> 逐字节相同。
    /// 只在 <see cref="CanShadeOver"/> 时调用。
    /// </summary>
    public void ShadeOver(int x, int y, Span<byte> destination, bool dstBgra)
    {
        int n = destination.Length / 4;
        fixed (byte* levelPtr = _level?.Pixels)
        fixed (byte* d = destination)
        {
            byte* basePtr = Source(levelPtr, out int rowBytes, out bool bgra);
            bool swap = bgra != dstBgra;
            if (_copy)
            {
                int sy = Math.Clamp(y + _shiftY, _y0, _y1);
                CopyOver((uint*)(basePtr + (long)sy * rowBytes) + (x + _shiftX), (uint*)d, n, ToFloat * _opacity, swap);
            }
            else if (_rows)
            {
                float tv = PrepareRows(basePtr, rowBytes, y);
                fixed (Vector4* pa = _rowA, pb = _rowB) Combine(pa + (x - _left), pb + (x - _left), tv, ToFloat * _opacity, (uint*)d, n, swap);
            }
            else
            {
                ShadeOverGeneral(basePtr, rowBytes, x, y, (uint*)d, n, ToFloat * _opacity, swap);
            }
        }
        GC.KeepAlive(_bitmap);
    }

    /// <summary>
    /// 任意仿射变换（旋转/错切）双线性采样的直接 SrcOver 合成：省去中间 <see cref="Vector4"/> 缓冲与 <see cref="Blender.BlendRow"/>，
    /// 并将扫描行切分为 [左钳制 | 内部无边界分支 | 右钳制]，内部 4 像素成组打包/混合，与 <see cref="ShadeGeneral"/> 逐字节一致。
    /// </summary>
    void ShadeOverGeneral(byte* basePtr, int rowBytes, int x, int y, uint* d, int n, float scale, bool swap)
    {
        float py = y + 0.5f;
        float m11 = _map.M11, m12 = _map.M12;
        // 保持与 ShadeGeneral 相同的浮点运算顺序：先 px * m11 + bu 再减 0.5f，保证与标量档逐位一致
        float bu = py * _map.M21 + _map.M31;
        float bv = py * _map.M22 + _map.M32;
        var vScale = Vector128.Create(scale);
        var order = SwapRedBlue;
        int x0 = _x0, x1 = _x1, y0 = _y0, y1 = _y1;

        // 求解安全内部区间 [inStart, inEnd)：区间内 floor(fu) ∈ [x0, x1 - 1] 且 floor(fv) ∈ [y0, y1 - 1]，
        // 保证 xa、xa + 1 ∈ [x0, x1] 且 ya、ya + 1 ∈ [y0, y1] 严格在源图内，零 ClampIndex 分支。
        int inStart = 0, inEnd = n;
        if (x1 <= x0 || y1 <= y0 || !float.IsFinite(m11) || !float.IsFinite(m12) || !float.IsFinite(bu) || !float.IsFinite(bv))
        {
            inStart = n;
        }
        else
        {
            double baseX = x + 0.5;
            double uAt0 = baseX * m11 + bu - 0.5;
            double vAt0 = baseX * m12 + bv - 0.5;
            if (!double.IsFinite(uAt0) || !double.IsFinite(vAt0))
            {
                inStart = n;
            }
            else
            {
                NarrowRange(uAt0, m11, x0, x1, ref inStart, ref inEnd);
                NarrowRange(vAt0, m12, y0, y1, ref inStart, ref inEnd);
                // 用 SampleBilinearInterior 完全相同的 float32 表达式校验端点（单调性保证区间内部严格不越界）
                while (inStart < inEnd && !IsSafeInteriorPixel(x + inStart + 0.5f, m11, m12, bu, bv, x0, x1, y0, y1))
                    inStart++;
                while (inStart < inEnd && !IsSafeInteriorPixel(x + inEnd - 0.5f, m11, m12, bu, bv, x0, x1, y0, y1))
                    inEnd--;
                if (inStart >= inEnd) inStart = inEnd = 0;
            }
        }

        int i = 0;
        for (; i < inStart; i++)
            OverPixel(SampleBilinearGeneral(basePtr, rowBytes, x + i + 0.5f, m11, m12, bu, bv, x0, x1, y0, y1) * vScale, d + i, swap);

        // 安全内部区间：4 像素成组无分支双线性采样 + 直接打包/OverQuad
        for (; i <= inEnd - 4; i += 4)
        {
            var q0 = SampleBilinearInterior(basePtr, rowBytes, x + i + 0.5f, m11, m12, bu, bv) * vScale;
            var q1 = SampleBilinearInterior(basePtr, rowBytes, x + i + 1.5f, m11, m12, bu, bv) * vScale;
            var q2 = SampleBilinearInterior(basePtr, rowBytes, x + i + 2.5f, m11, m12, bu, bv) * vScale;
            var q3 = SampleBilinearInterior(basePtr, rowBytes, x + i + 3.5f, m11, m12, bu, bv) * vScale;
            if (Vector128.Min(Vector128.Min(q0, q1), Vector128.Min(q2, q3)).GetElement(3) >= 1f)
            {
                var packed = Vector128.Narrow(Vector128.Narrow(ToByte(q0), ToByte(q1)), Vector128.Narrow(ToByte(q2), ToByte(q3)));
                (swap ? Vector128.Shuffle(packed, order) : packed).Store((byte*)(d + i));
                continue;
            }
            OverQuad(q0, q1, q2, q3, d + i, swap);
        }
        for (; i < inEnd; i++)
            OverPixel(SampleBilinearInterior(basePtr, rowBytes, x + i + 0.5f, m11, m12, bu, bv) * vScale, d + i, swap);

        for (; i < n; i++)
            OverPixel(SampleBilinearGeneral(basePtr, rowBytes, x + i + 0.5f, m11, m12, bu, bv, x0, x1, y0, y1) * vScale, d + i, swap);
    }

    static void NarrowRange(double val0, double step, double lo, double hi, ref int start, ref int end)
    {
        if (start >= end) return;
        if (step == 0.0)
        {
            if (!(val0 >= lo && val0 < hi)) start = end;
            return;
        }
        double a = (lo - val0) / step;
        double b = (hi - val0) / step;
        if (step < 0.0) (a, b) = (b, a);
        if (!double.IsFinite(a) || !double.IsFinite(b) || b < start || a >= end)
        {
            start = end;
            return;
        }
        if (a > start)
        {
            double ca = Math.Ceiling(a);
            start = ca >= end ? end : (int)ca;
        }
        if (b < end)
        {
            double fb = Math.Floor(b) + 1.0;
            end = fb <= start ? start : (fb < end ? (int)fb : end);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool IsSafeInteriorPixel(float px, float m11, float m12, float bu, float bv, int x0, int x1, int y0, int y1)
    {
        float fu = (px * m11 + bu) - 0.5f;
        float fv = (px * m12 + bv) - 0.5f;
        if (!float.IsFinite(fu) || !float.IsFinite(fv)) return false;
        float iu = MathF.Floor(fu), iv = MathF.Floor(fv);
        float tu = fu - iu, tv = fv - iv;
        return iu >= x0 && iu < x1 && iv >= y0 && iv < y1 && tu >= 0f && tu <= 1f && tv >= 0f && tv <= 1f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> SampleBilinearInterior(byte* basePtr, int rowBytes, float px, float m11, float m12, float bu, float bv)
    {
        float fu = (px * m11 + bu) - 0.5f, fv = (px * m12 + bv) - 0.5f;
        float iu = MathF.Floor(fu), iv = MathF.Floor(fv);
        int xa = (int)iu, ya = (int)iv;
        var t = Vector128.Create(fu - iu);
        byte* p0 = basePtr + (long)ya * rowBytes + xa * 4;
        var r0 = LoadPair(p0);
        var r1 = LoadPair(p0 + rowBytes);
        var a = Vector128.ConvertToSingle(Vector128.WidenLower(r0).AsInt32());
        a += (Vector128.ConvertToSingle(Vector128.WidenUpper(r0).AsInt32()) - a) * t;
        var b = Vector128.ConvertToSingle(Vector128.WidenLower(r1).AsInt32());
        b += (Vector128.ConvertToSingle(Vector128.WidenUpper(r1).AsInt32()) - b) * t;
        return a + (b - a) * Vector128.Create(fv - iv);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> SampleBilinearGeneral(byte* basePtr, int rowBytes, float px, float m11, float m12, float bu, float bv,
        int x0, int x1, int y0, int y1)
    {
        float fu = (px * m11 + bu) - 0.5f, fv = (px * m12 + bv) - 0.5f;
        float iu = MathF.Floor(fu), iv = MathF.Floor(fv);
        float tu = fu - iu, tv = fv - iv;
        if (!(tu >= 0 && tu <= 1)) tu = 0;
        if (!(tv >= 0 && tv <= 1)) tv = 0;
        int xa = ClampIndex(iu, x0, x1), xb = ClampIndex(iu + 1, x0, x1);
        int ya = ClampIndex(iv, y0, y1), yb = ClampIndex(iv + 1, y0, y1);
        if (xb == xa + 1)
        {
            var r0 = LoadPair(basePtr + (long)ya * rowBytes + xa * 4);
            var r1 = LoadPair(basePtr + (long)yb * rowBytes + xa * 4);
            var t = Vector128.Create(tu);
            var a = Vector128.ConvertToSingle(Vector128.WidenLower(r0).AsInt32());
            a += (Vector128.ConvertToSingle(Vector128.WidenUpper(r0).AsInt32()) - a) * t;
            var b = Vector128.ConvertToSingle(Vector128.WidenLower(r1).AsInt32());
            b += (Vector128.ConvertToSingle(Vector128.WidenUpper(r1).AsInt32()) - b) * t;
            return a + (b - a) * Vector128.Create(tv);
        }
        var c00 = Load(basePtr + (long)ya * rowBytes + xa * 4);
        var c10 = Load(basePtr + (long)ya * rowBytes + xb * 4);
        var c01 = Load(basePtr + (long)yb * rowBytes + xa * 4);
        var c11 = Load(basePtr + (long)yb * rowBytes + xb * 4);
        var top = c00 + (c10 - c00) * Vector128.Create(tu);
        var bottom = c01 + (c11 - c01) * Vector128.Create(tu);
        return top + (bottom - top) * Vector128.Create(tv);
    }

    /// <summary>取设备行 y 的上下两个源行（水平插值后）到 _rowA / _rowB，返回垂直小数部分；为 0 时只准备 _rowA。</summary>
    float PrepareRows(byte* basePtr, int rowBytes, int y)
    {
        float fv = (y + 0.5f) * _map.M22 + _map.M32 - 0.5f;
        float iv = MathF.Floor(fv), tv = fv - iv;
        if (!(tv >= 0 && tv <= 1)) tv = 0;
        int ya = ClampIndex(iv, _y0, _y1), yb = ClampIndex(iv + 1, _y0, _y1);
        if (_rowAY != ya && (_rowBY == ya || _rowAY == yb))
        {
            (_rowA, _rowB) = (_rowB, _rowA);
            (_rowAY, _rowBY) = (_rowBY, _rowAY);
        }
        if (_rowAY != ya) { InterpolateRow(basePtr + (long)ya * rowBytes, _rowA); _rowAY = ya; }
        if (yb == ya) return 0;   // 两行相同：插值结果就是这一行
        if (tv != 0 && _rowBY != yb) { InterpolateRow(basePtr + (long)yb * rowBytes, _rowB); _rowBY = yb; }
        return tv;
    }

    void InterpolateRow(byte* row, Vector4[] result)
    {
        fixed (int* column = _column)
        fixed (float* fraction = _fraction)
        fixed (Vector4* pr = result)
        {
            float* r = (float*)pr;
            int i = 0;
            for (; i < _pair0; i++) Load(row + column[i] * 4).Store(r + i * 4);
            int end = _pair1, width = _width;
            for (; i < end; i++)
            {
                var two = LoadPair(row + column[i] * 4);
                var c0 = Vector128.ConvertToSingle(Vector128.WidenLower(two).AsInt32());
                var c1 = Vector128.ConvertToSingle(Vector128.WidenUpper(two).AsInt32());
                (c0 + (c1 - c0) * Vector128.Create(fraction[i])).Store(r + i * 4);
            }
            for (; i < width; i++) Load(row + column[i] * 4).Store(r + i * 4);
        }
    }

    // 按浮点标量加载（ldr s / ldr d、movss / movsd）：整个寄存器一次写入。CreateScalarUnsafe(整数) 在 arm64 上生成 ins，
    // 会依赖寄存器原来的内容，把循环的相邻迭代串行化（实测慢约 4 倍）。
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Load(byte* p) =>
        Vector128.ConvertToSingle(Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<float>(p)).AsByte())).AsInt32());

    /// <summary>相邻两个纹素的 8 个通道（16 位）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<ushort> LoadPair(byte* p) =>
        Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<double>(p)).AsByte());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<uint> ToByte(Vector128<float> v)
    {
        v = v * Vector128.Create(255f) + Vector128.Create(0.5f);
        return Vector128.ConvertToInt32(Vector128.Min(Vector128.Max(v, Vector128<float>.Zero), Vector128.Create(255f))).AsUInt32();
    }

    static readonly Vector128<byte> SwapRedBlue = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);

    static void Combine(Vector4* a, Vector4* b, float tv, float scale, uint* d, int n, bool swap)
    {
        var t = Vector128.Create(tv); var s = Vector128.Create(scale); var order = SwapRedBlue;
        int i = 0;
        for (; i <= n - 4; i += 4)
        {
            var q0 = a[i].AsVector128(); var q1 = a[i + 1].AsVector128(); var q2 = a[i + 2].AsVector128(); var q3 = a[i + 3].AsVector128();
            if (tv != 0)
            {
                q0 += (b[i].AsVector128() - q0) * t; q1 += (b[i + 1].AsVector128() - q1) * t;
                q2 += (b[i + 2].AsVector128() - q2) * t; q3 += (b[i + 3].AsVector128() - q3) * t;
            }
            q0 *= s; q1 *= s; q2 *= s; q3 *= s;
            if (Vector128.Min(Vector128.Min(q0, q1), Vector128.Min(q2, q3)).GetElement(3) >= 1f)
            {
                var packed = Vector128.Narrow(Vector128.Narrow(ToByte(q0), ToByte(q1)), Vector128.Narrow(ToByte(q2), ToByte(q3)));
                (swap ? Vector128.Shuffle(packed, order) : packed).Store((byte*)(d + i));
                continue;
            }
            OverQuad(q0, q1, q2, q3, d + i, swap);
        }
        for (; i < n; i++)
        {
            var q = a[i].AsVector128();
            if (tv != 0) q += (b[i].AsVector128() - q) * t;
            OverPixel(q * s, d + i, swap);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void OverPixel(Vector128<float> source, uint* d, bool swap)
    {
        if (swap) source = Vector128.Shuffle(source, Vector128.Create(2, 1, 0, 3));
        var r = ToByte(source + Load((byte*)d) * Vector128.Create(ToFloat * (1 - source.GetElement(3))));
        var narrow = Vector128.Narrow(r, r);
        *d = Vector128.Narrow(narrow, narrow).AsUInt32().ToScalar();
    }

    /// <summary>四个相邻像素的 SrcOver：运算与 <see cref="OverPixel"/> 相同，目标一次读写 16 字节。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void OverQuad(Vector128<float> q0, Vector128<float> q1, Vector128<float> q2, Vector128<float> q3, uint* d, bool swap)
    {
        if (swap)
        {
            var order = Vector128.Create(2, 1, 0, 3);
            q0 = Vector128.Shuffle(q0, order); q1 = Vector128.Shuffle(q1, order); q2 = Vector128.Shuffle(q2, order); q3 = Vector128.Shuffle(q3, order);
        }
        var under = Vector128.Load((byte*)d);
        var lower = Vector128.WidenLower(under); var upper = Vector128.WidenUpper(under);
        q0 += Vector128.ConvertToSingle(Vector128.WidenLower(lower).AsInt32()) * Remaining(q0);
        q1 += Vector128.ConvertToSingle(Vector128.WidenUpper(lower).AsInt32()) * Remaining(q1);
        q2 += Vector128.ConvertToSingle(Vector128.WidenLower(upper).AsInt32()) * Remaining(q2);
        q3 += Vector128.ConvertToSingle(Vector128.WidenUpper(upper).AsInt32()) * Remaining(q3);
        Vector128.Narrow(Vector128.Narrow(ToByte(q0), ToByte(q1)), Vector128.Narrow(ToByte(q2), ToByte(q3))).Store((byte*)d);
    }

    /// <summary>目标字节的系数：(1 − 源 alpha) / 255。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector128<float> Remaining(Vector128<float> source) =>
        Vector128.Create(ToFloat) * (Vector128<float>.One - Vector128.Shuffle(source, Vector128.Create(3, 3, 3, 3)));

    /// <param name="scale">源字节的系数：不透明度 / 255。</param>
    static void CopyOver(uint* s, uint* d, int n, float scale, bool swap)
    {
        var alpha = Vector128.Create(0xFF000000u); var order = SwapRedBlue; var k = Vector128.Create(scale);
        bool full = scale == ToFloat;
        int i = 0;
        for (; i <= n - 4; i += 4)
        {
            var v = Vector128.Load(s + i);
            if (full && (v & alpha) == alpha) { (swap ? Vector128.Shuffle(v.AsByte(), order).AsUInt32() : v).Store(d + i); continue; }
            if (v == Vector128<uint>.Zero) continue;
            var lower = Vector128.WidenLower(v.AsByte()); var upper = Vector128.WidenUpper(v.AsByte());
            OverQuad(Vector128.ConvertToSingle(Vector128.WidenLower(lower).AsInt32()) * k, Vector128.ConvertToSingle(Vector128.WidenUpper(lower).AsInt32()) * k,
                Vector128.ConvertToSingle(Vector128.WidenLower(upper).AsInt32()) * k, Vector128.ConvertToSingle(Vector128.WidenUpper(upper).AsInt32()) * k, d + i, swap);
        }
        for (; i < n; i++) OverPixel(Load((byte*)(s + i)) * k, d + i, swap);
    }

    /// <summary>逐像素的通用实现（任意仿射变换、最近邻）；按行的实现以它为准。</summary>
    void ShadeGeneral(int x, int y, Span<Vector4> destination)
    {
        const float k = 1 / 255f;
        fixed (byte* levelPtr = _level?.Pixels)
        {
            byte* basePtr = Source(levelPtr, out int rowBytes, out bool bgra);
            bool pairs = Vector128.IsHardwareAccelerated && Kernels.Active != SimdTier.Scalar;
            float py = y + 0.5f;
            float bu = py * _map.M21 + _map.M31, bv = py * _map.M22 + _map.M32;
            for (int i = 0; i < destination.Length; i++)
            {
                float px = x + i + 0.5f;
                float u = px * _map.M11 + bu, v = px * _map.M12 + bv;
                Vector4 c;
                if (_nearest)
                {
                    c = Texel(basePtr, rowBytes, ClampIndex(MathF.Floor(u), _x0, _x1), ClampIndex(MathF.Floor(v), _y0, _y1));
                }
                else
                {
                    float fu = u - 0.5f, fv = v - 0.5f;
                    float iu = MathF.Floor(fu), iv = MathF.Floor(fv);
                    float tu = fu - iu, tv = fv - iv;
                    if (!(tu >= 0 && tu <= 1)) tu = 0;
                    if (!(tv >= 0 && tv <= 1)) tv = 0;
                    int xa = ClampIndex(iu, _x0, _x1), xb = ClampIndex(iu + 1, _x0, _x1);
                    int ya = ClampIndex(iv, _y0, _y1), yb = ClampIndex(iv + 1, _y0, _y1);
                    if (pairs && xb == xa + 1)
                    {
                        // 左右纹素相邻：每行一次读 8 字节再展开，运算与逐个读取相同
                        var r0 = LoadPair(basePtr + (long)ya * rowBytes + xa * 4);
                        var r1 = LoadPair(basePtr + (long)yb * rowBytes + xa * 4);
                        var t = Vector128.Create(tu);
                        var a = Vector128.ConvertToSingle(Vector128.WidenLower(r0).AsInt32());
                        a += (Vector128.ConvertToSingle(Vector128.WidenUpper(r0).AsInt32()) - a) * t;
                        var b = Vector128.ConvertToSingle(Vector128.WidenLower(r1).AsInt32());
                        b += (Vector128.ConvertToSingle(Vector128.WidenUpper(r1).AsInt32()) - b) * t;
                        c = (a + (b - a) * Vector128.Create(tv)).AsVector4();
                    }
                    else
                    {
                        var c00 = Texel(basePtr, rowBytes, xa, ya);
                        var c10 = Texel(basePtr, rowBytes, xb, ya);
                        var c01 = Texel(basePtr, rowBytes, xa, yb);
                        var c11 = Texel(basePtr, rowBytes, xb, yb);
                        var top = c00 + (c10 - c00) * tu;
                        var bottom = c01 + (c11 - c01) * tu;
                        c = top + (bottom - top) * tv;
                    }
                }
                c *= k * _opacity;
                destination[i] = bgra ? new Vector4(c.Z, c.Y, c.X, c.W) : c;
            }
        }
        // 位图有终结器：读完像素之前不能被回收
        GC.KeepAlive(_bitmap);
    }

    /// <summary>浮点下标钳制到 [lo, hi]（NaN 按 lo）后转为整数；先在浮点域钳制，巨大的坐标也不会溢出。</summary>
    static int ClampIndex(float v, int lo, int hi) => !(v > lo) ? lo : v >= hi ? hi : (int)v;

    static Vector4 Texel(byte* basePtr, int rowBytes, int x, int y)
    {
        byte* p = basePtr + (long)y * rowBytes + x * 4;
        return new Vector4(p[0], p[1], p[2], p[3]);
    }
}
