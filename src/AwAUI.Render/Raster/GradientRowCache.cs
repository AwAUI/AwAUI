using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

/// <summary>
/// 渐变的形状参数（按内容比较，不含色标、变换与展开模式）。跨帧缓存的行颜色不只取决于色标：同样的色标配上不同的起点、
/// 圆心或半径，画出的行不一样。所以行的键在色标与逆变换之外还要带上这组几何参数。
/// 全部字段都用逐位可比较的值（浮点按 <see cref="KeyHash.Same(float, float)"/>，NaN 等于 NaN），所以键总是等于它自己。
/// </summary>
internal readonly struct GradientShape : IEquatable<GradientShape>
{
    public const byte KindLinear = 0;
    public const byte KindRadial = 1;
    public const byte KindConical = 2;
    public const byte KindConic = 3;

    readonly byte _kind;
    readonly byte _spread;
    readonly float _f0, _f1, _f2, _f3;
    readonly double _d0, _d1, _d2, _d3, _d4, _d5, _d6, _d7;
    readonly int _hash;

    GradientShape(byte kind, SpreadMode spread, float f0, float f1, float f2, float f3,
        double d0, double d1, double d2, double d3, double d4, double d5, double d6, double d7)
    {
        _kind = kind;
        _spread = (byte)spread;
        _f0 = f0; _f1 = f1; _f2 = f2; _f3 = f3;
        _d0 = d0; _d1 = d1; _d2 = d2; _d3 = d3; _d4 = d4; _d5 = d5; _d6 = d6; _d7 = d7;
        int h = HashCodeCompat.Combine(kind, _spread, f0.GetHashCode(), f1.GetHashCode());
        h = HashCodeCompat.Combine(h, f2.GetHashCode(), f3.GetHashCode(), d0.GetHashCode());
        h = HashCodeCompat.Combine(h, d1.GetHashCode(), d2.GetHashCode(), d3.GetHashCode());
        h = HashCodeCompat.Combine(h, d4.GetHashCode(), d5.GetHashCode(), d6.GetHashCode());
        h = HashCodeCompat.Combine(h, d7.GetHashCode(), 0, 0);
        _hash = h;
    }

    /// <summary>线性渐变：起点与方向向量（渐变空间，与 <c>GradientShader</c> 的求值输入相同）。</summary>
    public static GradientShape Linear(float startX, float startY, float axisX, float axisY, SpreadMode spread) =>
        new(KindLinear, spread, startX, startY, axisX, axisY, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>简单径向渐变：圆心与半径的倒数（值的取值方式与求值时相同，半径过大时倒数为 0 也不会碰撞）。</summary>
    public static GradientShape Radial(float centerX, float centerY, float invRadius, SpreadMode spread) =>
        new(KindRadial, spread, centerX, centerY, invRadius, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>双点锥形渐变：归一化参数（见 <c>GradientShader.ConicalParameters</c>）与展开模式（参与 <c>ApplySpread</c>）。</summary>
    public static GradientShape Conical(double fx, double fy, double norm, double cdx, double cdy,
        double r0, double dr, double a, SpreadMode spread) =>
        new(KindConical, spread, 0, 0, 0, 0, fx, fy, norm, cdx, cdy, r0, dr, a);

    /// <summary>锥形渐变：圆心、起始角、转数 → t 的仿射参数（见 <c>ConicGradientBrush.SweepParameters</c>）与展开模式。</summary>
    public static GradientShape Conic(float centerX, float centerY, float startAngle, float sweepBias, float sweepScale, SpreadMode spread) =>
        new(KindConic, spread, centerX, centerY, startAngle, sweepBias, sweepScale, 0, 0, 0, 0, 0, 0, 0);

    public bool Equals(GradientShape other)
    {
        if (_hash != other._hash || _kind != other._kind || _spread != other._spread) return false;
        if (!(KeyHash.Same(_f0, other._f0) && KeyHash.Same(_f1, other._f1)
            && KeyHash.Same(_f2, other._f2) && KeyHash.Same(_f3, other._f3))) return false;
        return _d0.Equals(other._d0) && _d1.Equals(other._d1) && _d2.Equals(other._d2) && _d3.Equals(other._d3)
            && _d4.Equals(other._d4) && _d5.Equals(other._d5) && _d6.Equals(other._d6) && _d7.Equals(other._d7);
    }

    public override bool Equals(object? obj) => obj is GradientShape s && Equals(s);
    public override int GetHashCode() => _hash;
}

/// <summary>
/// 渐变行颜色的键：色标内容（<see cref="StopsKey"/>）+ 形状（<see cref="GradientShape"/>）+ 设备像素 → 渐变空间的逆变换
/// + 绝对行号 y、起始列 x、像素数 count、目标通道顺序。
/// 按内容而不是画刷引用作键：整帧失效（完整重录）每帧都会重建画刷对象，内容相同的画刷仍然命中。
/// </summary>
internal readonly struct GradientRowKey : IEquatable<GradientRowKey>
{
    readonly StopsKey _stops;
    readonly GradientShape _shape;
    readonly Matrix3x2 _inverse;
    readonly int _y, _x, _count;
    readonly bool _bgra;
    readonly int _hash;

    /// <param name="stops">已经 Freeze 的色标键（同一画刷的所有行共享一份）。</param>
    public GradientRowKey(in StopsKey stops, in GradientShape shape, in Matrix3x2 inverse, int y, int x, int count, bool bgra)
    {
        _stops = stops;
        _shape = shape;
        _inverse = inverse;
        _y = y; _x = x; _count = count; _bgra = bgra;
        int h = HashCodeCompat.Combine(stops.GetHashCode(), shape.GetHashCode(), y, x);
        h = HashCodeCompat.Combine(h, count, bgra ? 1 : 0, inverse.M11.GetHashCode());
        h = HashCodeCompat.Combine(h, inverse.M12.GetHashCode(), inverse.M21.GetHashCode(), inverse.M22.GetHashCode());
        h = HashCodeCompat.Combine(h, inverse.M31.GetHashCode(), inverse.M32.GetHashCode(), 0);
        _hash = h;
    }

    public bool Equals(GradientRowKey other)
    {
        if (_hash != other._hash || _y != other._y || _x != other._x || _count != other._count || _bgra != other._bgra)
            return false;
        if (!_shape.Equals(other._shape)) return false;
        if (!(KeyHash.Same(_inverse.M11, other._inverse.M11) && KeyHash.Same(_inverse.M12, other._inverse.M12)
            && KeyHash.Same(_inverse.M21, other._inverse.M21) && KeyHash.Same(_inverse.M22, other._inverse.M22)
            && KeyHash.Same(_inverse.M31, other._inverse.M31) && KeyHash.Same(_inverse.M32, other._inverse.M32)))
            return false;
        return _stops.Equals(other._stops);
    }

    public override bool Equals(object? obj) => obj is GradientRowKey k && Equals(k);
    public override int GetHashCode() => _hash;

    /// <summary>这一行覆盖的像素数（与 <c>packed</c> 的字节数 / 4 一致）。</summary>
    public int Count => _count;

    /// <summary>
    /// 除行号 y 之外与 <paramref name="other"/> 相同（同一个渐变、同一组列、同一逆变换与色标）。
    /// 用于识别「一条本身就超过缓存预算的渐变」：它按行顺序流入，淘汰队尾永远是自己，再插入只会每帧白白拷贝。
    /// </summary>
    public bool SameStreamExceptRow(in GradientRowKey other)
    {
        if (_x != other._x || _count != other._count || _bgra != other._bgra) return false;
        if (!_shape.Equals(other._shape)) return false;
        if (!(KeyHash.Same(_inverse.M11, other._inverse.M11) && KeyHash.Same(_inverse.M12, other._inverse.M12)
            && KeyHash.Same(_inverse.M21, other._inverse.M21) && KeyHash.Same(_inverse.M22, other._inverse.M22)
            && KeyHash.Same(_inverse.M31, other._inverse.M31) && KeyHash.Same(_inverse.M32, other._inverse.M32)))
            return false;
        return _stops.Equals(other._stops);
    }
}

/// <summary>
/// 渐变行颜色的跨帧缓存（每个 <see cref="RasterContext"/> 一份，即每个窗口渲染目标一份）。
/// 存整行的预乘 32 位颜色（目标通道顺序）；命中时整行 / 整段直接写入，不再逐像素求 t、插值查找表。
/// <para>
/// 只缓存「整行 alpha ≥ 1」的行（即 <see cref="Kernels.TryPackOpaque"/> 能接受的行）；覆盖率不足 1 的行
/// （例如圆角边缘）在命中时逐段回退到 <c>GradientShader.Shade</c> + <c>Blender.BlendRow</c>，所以输出逐字节不变。
/// </para>
/// LRU 淘汰，总量不超过 <see cref="MaxPixels"/> 个像素或 <see cref="MaxBytes"/> 字节（先到者为准）。
/// 不是线程安全的：与 <see cref="RasterContext"/> 相同，一个实例同一时间只服务一次渲染。
/// </summary>
internal sealed class GradientRowCache
{
    /// <summary>缓存的行至少这么多像素：更短的行逐像素着色的开销与命中后的 memcpy 相当（外加比较与淘汰的开销）。</summary>
    public const int MinSpan = 256;

    /// <summary>最多缓存的像素数（4M 像素 × 4 字节 = 16 MB 预乘颜色）。</summary>
    public const long MaxPixels = 4_000_000;

    /// <summary>最多占用的字节数（含 32 位颜色；键与链表节点的开销很小）。</summary>
    public const long MaxBytes = 16L * 1024 * 1024;

    readonly Dictionary<GradientRowKey, Entry> _map = new();
    Entry? _head, _tail;
    long _pixels, _bytes;

    /// <summary>命中的行数（诊断与测试）。</summary>
    public long Hits { get; private set; }

    /// <summary>未命中的行数（诊断与测试）。</summary>
    public long Misses { get; private set; }

    /// <summary>因超出预算被淘汰的条目数（诊断与测试）。</summary>
    public long Evictions { get; private set; }

    /// <summary>当前缓存的像素数（诊断与测试）。</summary>
    public long CachedPixels => _pixels;

    /// <summary>当前缓存的字节数（诊断与测试）。</summary>
    public long CachedBytes => _bytes;

    /// <summary>当前条目数（诊断与测试）。</summary>
    public int Entries => _map.Count;

    /// <summary>查一行。命中时返回的数组属于缓存，不可修改，且在后续 <see cref="Store"/> 之前有效。</summary>
    public bool TryGet(in GradientRowKey key, out byte[] packed)
    {
        if (_map.TryGetValue(key, out var e))
        {
            MoveToFront(e);
            Hits++;
            packed = e.Packed;
            return true;
        }
        Misses++;
        packed = Array.Empty<byte>();
        return false;
    }

    /// <summary>
    /// 是否值得为这一行着色并装箱：行太短、超过总预算，或缓存已满且队尾就是同一条渐变的更早一行
    /// （单条渐变本身就装不下，逐行流入只会每帧把整条缓存换一遍）时返回 false。
    /// </summary>
    public bool CanStore(in GradientRowKey key, int count)
    {
        if (count < MinSpan || count > MaxPixels) return false;
        if (_pixels + count <= MaxPixels && _bytes + count * 4L <= MaxBytes) return true;
        return _tail is { } tail && !tail.Key.SameStreamExceptRow(key);
    }

    /// <summary>存入一行（<paramref name="packed"/> 为目标通道顺序的预乘字节，每个像素 4 字节）。</summary>
    public void Store(in GradientRowKey key, ReadOnlySpan<byte> packed)
    {
        int count = key.Count;
        if (packed.Length != count * 4)
            throw new ArgumentException("Gradient row packed length does not match the key's pixel count.", nameof(packed));
        if (!CanStore(key, count)) return;

        if (_map.TryGetValue(key, out var existing))
        {
            packed.CopyTo(existing.Packed);
            MoveToFront(existing);
            return;
        }

        // 预算已满时优先原地复用队尾同长度的 Entry 与 byte[] 缓冲，彻底消除动态渐变场景下每帧 MB 级的数组分配与 GC
        Entry? recycled = null;
        while ((_pixels + count > MaxPixels || _bytes + packed.Length > MaxBytes) && _tail is { } oldest)
        {
            if (oldest.Key.SameStreamExceptRow(key)) return;
            Unlink(oldest);
            _map.Remove(oldest.Key);
            _pixels -= oldest.Packed.Length >> 2;
            _bytes -= oldest.Packed.Length;
            Evictions++;
            if (recycled is null && oldest.Packed.Length == packed.Length)
                recycled = oldest;
        }

        Entry entry;
        if (recycled is not null)
        {
            packed.CopyTo(recycled.Packed);
            recycled.Key = key;
            entry = recycled;
        }
        else
        {
            entry = new Entry(key, packed.ToArray());
        }

        _map[entry.Key] = entry;
        _pixels += count;
        _bytes += entry.Packed.Length;
        MoveToFront(entry);
    }

    /// <summary>
    /// 存入一行并接管 <paramref name="packed"/> 的所有权（长度必须为 <c>key.Count * 4</c>；调用方之后不得再使用该数组）。
    /// 缓冲已经是新数组时省掉 <see cref="Store"/> 里的一次拷贝。
    /// </summary>
    public void StoreOwned(in GradientRowKey key, byte[] packed)
    {
        if (packed.Length != key.Count * 4)
            throw new ArgumentException("Gradient row packed length does not match the key's pixel count.", nameof(packed));
        int count = key.Count;
        if (!CanStore(key, count)) return;
        if (_map.TryGetValue(key, out var existing))
        {
            // 键相同意味着 count 相同（count 在键里），长度一定相等
            packed.AsSpan(0, existing.Packed.Length).CopyTo(existing.Packed);
            MoveToFront(existing);
            return;
        }
        while ((_pixels + count > MaxPixels || _bytes + packed.Length > MaxBytes) && _tail is { } oldest)
        {
            if (oldest.Key.SameStreamExceptRow(key)) return;
            Unlink(oldest);
            _map.Remove(oldest.Key);
            _pixels -= oldest.Packed.Length >> 2;
            _bytes -= oldest.Packed.Length;
            Evictions++;
        }
        var entry = new Entry(key, packed);
        _map[entry.Key] = entry;
        _pixels += count;
        _bytes += entry.Packed.Length;
        MoveToFront(entry);
    }

    /// <summary>清空缓存（目标位图尺寸或缩放变化时调用：旧的行颜色对应的是另一套设备像素）。</summary>
    public void Clear()
    {
        _map.Clear();
        _head = _tail = null;
        _pixels = 0;
        _bytes = 0;
        Hits = Misses = Evictions = 0;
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

    sealed class Entry
    {
        public Entry(GradientRowKey key, byte[] packed) { Key = key; Packed = packed; }
        public GradientRowKey Key { get; set; }
        public byte[] Packed { get; }
        public Entry? Prev, Next;
    }
}
