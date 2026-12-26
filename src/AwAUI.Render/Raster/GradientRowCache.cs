using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

internal readonly record struct LinearGradientShape(float StartX, float StartY, float AxisX, float AxisY, SpreadMode Spread);
internal readonly record struct RadialGradientShape(float CenterX, float CenterY, float InvRadius, SpreadMode Spread);
internal readonly record struct ConicGradientShape(float CenterX, float CenterY, float StartAngle, float SweepBias, float SweepScale, SpreadMode Spread);
internal readonly record struct TwoPointConicalShape(double Fx, double Fy, double Norm, double Cdx, double Cdy, double R0, double Dr, double A, SpreadMode Spread);

/// <summary>
/// 渐变的形状参数（零装箱自定义 C# 15 Union，按内容比较，不含色标与逆变换）。各变体通过显式重叠负载共享内存，
/// 线性 / 径向 / 锥形渐变只哈希和比较自己实际使用的浮点字段，不为双点锥形的 8 个 double 付费。
/// 全部字段都用逐位可比较的值（浮点按 <see cref="KeyHash.Same(float, float)"/>，NaN 等于 NaN），所以键总是等于它自己。
/// </summary>
[Union]
internal readonly struct GradientShape : IUnion, IEquatable<GradientShape>
{
    public const byte KindLinear = 1;
    public const byte KindRadial = 2;
    public const byte KindConical = 3;
    public const byte KindConic = 4;

    [StructLayout(LayoutKind.Explicit)]
    struct Payload
    {
        [FieldOffset(0)] public float F0;
        [FieldOffset(4)] public float F1;
        [FieldOffset(8)] public float F2;
        [FieldOffset(12)] public float F3;
        [FieldOffset(16)] public float F4;

        [FieldOffset(0)] public double D0;
        [FieldOffset(8)] public double D1;
        [FieldOffset(16)] public double D2;
        [FieldOffset(24)] public double D3;
        [FieldOffset(32)] public double D4;
        [FieldOffset(40)] public double D5;
        [FieldOffset(48)] public double D6;
        [FieldOffset(56)] public double D7;
    }

    readonly Payload _p;
    readonly int _hash;
    readonly byte _tag;
    readonly byte _spread;

    public GradientShape(LinearGradientShape s)
    {
        _tag = KindLinear;
        _spread = (byte)s.Spread;
        _p = new Payload { F0 = s.StartX, F1 = s.StartY, F2 = s.AxisX, F3 = s.AxisY };
        int h = HashCodeCompat.Combine(KindLinear, _spread, s.StartX.GetHashCode(), s.StartY.GetHashCode());
        _hash = HashCodeCompat.Combine(h, s.AxisX.GetHashCode(), s.AxisY.GetHashCode());
    }

    public GradientShape(RadialGradientShape s)
    {
        _tag = KindRadial;
        _spread = (byte)s.Spread;
        _p = new Payload { F0 = s.CenterX, F1 = s.CenterY, F2 = s.InvRadius };
        int h = HashCodeCompat.Combine(KindRadial, _spread, s.CenterX.GetHashCode(), s.CenterY.GetHashCode());
        _hash = HashCodeCompat.Combine(h, s.InvRadius.GetHashCode());
    }

    public GradientShape(ConicGradientShape s)
    {
        _tag = KindConic;
        _spread = (byte)s.Spread;
        _p = new Payload { F0 = s.CenterX, F1 = s.CenterY, F2 = s.StartAngle, F3 = s.SweepBias, F4 = s.SweepScale };
        int h = HashCodeCompat.Combine(KindConic, _spread, s.CenterX.GetHashCode(), s.CenterY.GetHashCode());
        _hash = HashCodeCompat.Combine(h, s.StartAngle.GetHashCode(), s.SweepBias.GetHashCode(), s.SweepScale.GetHashCode());
    }

    public GradientShape(TwoPointConicalShape s)
    {
        _tag = KindConical;
        _spread = (byte)s.Spread;
        _p = new Payload { D0 = s.Fx, D1 = s.Fy, D2 = s.Norm, D3 = s.Cdx, D4 = s.Cdy, D5 = s.R0, D6 = s.Dr, D7 = s.A };
        int h = HashCodeCompat.Combine(KindConical, _spread, s.Fx.GetHashCode(), s.Fy.GetHashCode());
        h = HashCodeCompat.Combine(h, s.Norm.GetHashCode(), s.Cdx.GetHashCode(), s.Cdy.GetHashCode());
        _hash = HashCodeCompat.Combine(h, s.R0.GetHashCode(), s.Dr.GetHashCode(), s.A.GetHashCode());
    }

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        KindLinear => new LinearGradientShape(_p.F0, _p.F1, _p.F2, _p.F3, (SpreadMode)_spread),
        KindRadial => new RadialGradientShape(_p.F0, _p.F1, _p.F2, (SpreadMode)_spread),
        KindConic => new ConicGradientShape(_p.F0, _p.F1, _p.F2, _p.F3, _p.F4, (SpreadMode)_spread),
        KindConical => new TwoPointConicalShape(_p.D0, _p.D1, _p.D2, _p.D3, _p.D4, _p.D5, _p.D6, _p.D7, (SpreadMode)_spread),
        _ => null,
    };

    public bool TryGetValue(out LinearGradientShape value)
    {
        if (_tag == KindLinear) { value = new LinearGradientShape(_p.F0, _p.F1, _p.F2, _p.F3, (SpreadMode)_spread); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out RadialGradientShape value)
    {
        if (_tag == KindRadial) { value = new RadialGradientShape(_p.F0, _p.F1, _p.F2, (SpreadMode)_spread); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out ConicGradientShape value)
    {
        if (_tag == KindConic) { value = new ConicGradientShape(_p.F0, _p.F1, _p.F2, _p.F3, _p.F4, (SpreadMode)_spread); return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out TwoPointConicalShape value)
    {
        if (_tag == KindConical) { value = new TwoPointConicalShape(_p.D0, _p.D1, _p.D2, _p.D3, _p.D4, _p.D5, _p.D6, _p.D7, (SpreadMode)_spread); return true; }
        value = default;
        return false;
    }

    /// <summary>线性渐变：起点与方向向量（渐变空间，与 <c>GradientShader</c> 的求值输入相同）。</summary>
    public static GradientShape Linear(float startX, float startY, float axisX, float axisY, SpreadMode spread) =>
        new(new LinearGradientShape(startX, startY, axisX, axisY, spread));

    /// <summary>简单径向渐变：圆心与半径的倒数（值的取值方式与求值时相同，半径过大时倒数为 0 也不会碰撞）。</summary>
    public static GradientShape Radial(float centerX, float centerY, float invRadius, SpreadMode spread) =>
        new(new RadialGradientShape(centerX, centerY, invRadius, spread));

    /// <summary>双点锥形渐变：归一化参数（见 <c>GradientShader.ConicalParameters</c>）与展开模式（参与 <c>ApplySpread</c>）。</summary>
    public static GradientShape Conical(double fx, double fy, double norm, double cdx, double cdy,
        double r0, double dr, double a, SpreadMode spread) =>
        new(new TwoPointConicalShape(fx, fy, norm, cdx, cdy, r0, dr, a, spread));

    /// <summary>锥形渐变：圆心、起始角、转数 → t 的仿射参数（见 <c>ConicGradientBrush.SweepParameters</c>）与展开模式。</summary>
    public static GradientShape Conic(float centerX, float centerY, float startAngle, float sweepBias, float sweepScale, SpreadMode spread) =>
        new(new ConicGradientShape(centerX, centerY, startAngle, sweepBias, sweepScale, spread));

    public bool Equals(GradientShape other)
    {
        if (_hash != other._hash || _tag != other._tag || _spread != other._spread) return false;
        return _tag switch
        {
            KindLinear => KeyHash.Same(_p.F0, other._p.F0) && KeyHash.Same(_p.F1, other._p.F1)
                && KeyHash.Same(_p.F2, other._p.F2) && KeyHash.Same(_p.F3, other._p.F3),
            KindRadial => KeyHash.Same(_p.F0, other._p.F0) && KeyHash.Same(_p.F1, other._p.F1)
                && KeyHash.Same(_p.F2, other._p.F2),
            KindConic => KeyHash.Same(_p.F0, other._p.F0) && KeyHash.Same(_p.F1, other._p.F1)
                && KeyHash.Same(_p.F2, other._p.F2) && KeyHash.Same(_p.F3, other._p.F3)
                && KeyHash.Same(_p.F4, other._p.F4),
            KindConical => _p.D0.Equals(other._p.D0) && _p.D1.Equals(other._p.D1)
                && _p.D2.Equals(other._p.D2) && _p.D3.Equals(other._p.D3)
                && _p.D4.Equals(other._p.D4) && _p.D5.Equals(other._p.D5)
                && _p.D6.Equals(other._p.D6) && _p.D7.Equals(other._p.D7),
            _ => true,
        };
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
    long _maxBytes = MaxBytes;

    /// <summary>当前渐变行缓存预算。</summary>
    public long MaxBytesBudget => _maxBytes;

    /// <summary>调整预算并立即淘汰超出部分。低内存设备可在首帧前设置较小值。</summary>
    public void SetMaxBytes(long maxBytes)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        _maxBytes = Math.Min(MaxBytes, maxBytes);
        while (_bytes > _maxBytes && _tail is { } oldest)
        {
            Unlink(oldest);
            _map.Remove(oldest.Key);
            _pixels -= oldest.Packed.Length >> 2;
            _bytes -= oldest.Packed.Length;
            Evictions++;
        }
    }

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
        if (_pixels + count <= MaxPixels && _bytes + count * 4L <= _maxBytes) return true;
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
        while ((_pixels + count > MaxPixels || _bytes + packed.Length > _maxBytes) && _tail is { } oldest)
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
        while ((_pixels + count > MaxPixels || _bytes + packed.Length > _maxBytes) && _tail is { } oldest)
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
