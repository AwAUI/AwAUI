using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

/// <summary>
/// 字形掩码缓存的键（design/03「渲染相关」）：字型（按对象引用）+ 轴取值 + 字形 + 设备字号桶 + 子像素 x 偏移 + 样式
/// （合成加粗时还有设备像素下的加宽量：它由逻辑字号决定，同一设备字号在不同缩放下加宽量不同）。
/// 只有「均匀正缩放 + 平移」的变换走缓存，缩放已折算进设备字号，因此变换类别只有这一种；
/// 旋转、错切与非均匀缩放直接按路径填充，不入缓存。y 方向对齐到整像素，不参与键。
/// </summary>
internal readonly struct GlyphKey : IEquatable<GlyphKey>
{
    /// <summary>设备字号的量化步长：1/64 px。</summary>
    public const int SizeScale = 64;

    /// <summary>子像素 x 偏移的量化级数：1/4 px。</summary>
    public const int SubpixelSteps = 4;

    /// <summary>合成加粗加宽量的量化步长：1/256 px。</summary>
    public const int BoldScale = 256;

    public GlyphKey(FontFace face, FontVariation variation, ushort glyph, int sizeBucket, byte subpixelX, GlyphStyle style, int boldBucket = 0)
    {
        Face = face;
        Variation = variation;
        Glyph = glyph;
        SizeBucket = sizeBucket;
        SubpixelX = subpixelX;
        Style = style;
        BoldBucket = (style & GlyphStyle.SyntheticBold) != 0 ? boldBucket : 0;
    }

    public FontFace Face { get; }
    public FontVariation Variation { get; }
    public ushort Glyph { get; }

    /// <summary>设备字号 × <see cref="SizeScale"/>（取整）。</summary>
    public int SizeBucket { get; }

    /// <summary>0 .. <see cref="SubpixelSteps"/> − 1。</summary>
    public byte SubpixelX { get; }

    public GlyphStyle Style { get; }

    /// <summary>合成加粗的加宽量（设备像素）× <see cref="BoldScale"/>（取整）；不加粗时为 0。</summary>
    public int BoldBucket { get; }

    public float DeviceSize => SizeBucket / (float)SizeScale;

    /// <summary>合成加粗的加宽量（设备像素）。</summary>
    public float BoldExtent => BoldBucket / (float)BoldScale;

    public bool Equals(GlyphKey other) =>
        ReferenceEquals(Face, other.Face) && Glyph == other.Glyph && SizeBucket == other.SizeBucket
        && SubpixelX == other.SubpixelX && Style == other.Style && BoldBucket == other.BoldBucket
        && Variation.Equals(other.Variation);

    public override bool Equals(object? obj) => obj is GlyphKey k && Equals(k);

    public override int GetHashCode()
    {
        // 每进程随机种子（KeyHash）：字形 id、字号来自绘制内容，固定的组合可被离线构造出大量碰撞
        int h = HashCodeCompat.Combine(HashCodeCompat.Combine(KeyHash.Seed, RuntimeHelpers.GetHashCode(Face)), Glyph, SizeBucket,
            SubpixelX | ((int)Style << 8) | (BoldBucket << 16));
        return Variation.IsDefault ? h : HashCodeCompat.Combine(h, Variation.GetHashCode());
    }
}

/// <summary>影响字形掩码的样式位。</summary>
[Flags]
internal enum GlyphStyle : byte
{
    None = 0,
    SyntheticBold = 1,
    SyntheticOblique = 2,
    /// <summary>不抗锯齿（<see cref="Graphics.Paint.AntiAlias"/> 为 false）。</summary>
    Aliased = 4,
    /// <summary>中亮前景色（如深色主题语法高亮色）：补偿 sRGB 线性混合导致的轻微笔画偏淡。</summary>
    MidForeground = 8,
    /// <summary>高亮度前景色（深底浅字）：按 Skia/DirectWrite 感知伽马补偿 sRGB 混合亮度损失并增强小字号清晰度。</summary>
    LightForeground = 16,
    /// <summary>按物理位置从左到右排列的三通道 LCD 掩码（不含面板 RGB/BGR 顺序）。</summary>
    Lcd = 32,
}

/// <summary>
/// 一个字形的 A8 或 LCD 覆盖率掩码。<see cref="Left"/>、<see cref="Top"/> 是掩码左上角相对字形原点所在整像素的偏移；
/// 原点的小数部分（子像素 x）已经烘焙进掩码。
/// </summary>
internal sealed class GlyphMask
{
    /// <summary>每个条目在字节预算中额外计入的固定开销（对象头、字典槽等的粗略估计）。</summary>
    public const int Overhead = 96;

    public GlyphMask(GlyphKey key, byte[]? coverage, int left, int top, int width, int height, bool tooLarge = false)
    {
        Key = key;
        Coverage = coverage;
        Left = left;
        Top = top;
        Width = width;
        Height = height;
        TooLarge = tooLarge;
    }

    public GlyphKey Key { get; }

    /// <summary>行优先，每像素 A8 为 1 字节、LCD 为 3 字节；空字形或 <see cref="TooLarge"/> 时为 null。</summary>
    public byte[]? Coverage { get; }

    public int Left { get; }
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>掩码超出尺寸上限：调用方改为直接填充轮廓路径（记录下来避免每帧重复尝试）。</summary>
    public bool TooLarge { get; }

    public bool IsEmpty => Coverage is null;

    public long Bytes => (Coverage?.Length ?? 0) + Overhead;

    /// <summary>GPU 后端：掩码在图集中的位置；所在页被淘汰后失效，从 <see cref="Coverage"/> 重新上传。软件后端不用。</summary>
    internal Gpu.Atlas.AtlasSlot Slot;

    // LRU 双向链表（头部为最近使用）
    internal GlyphMask? Prev;
    internal GlyphMask? Next;
    /// <summary>最近一次被提升到 LRU 链表头时的世代号，同帧内重复命中同一字形时跳过 MoveToFront 指针改写。</summary>
    internal long LastTouchEpoch;
}

internal static class GlyphMaskExtensions
{
    extension(GlyphMask mask)
    {
        /// <summary>按掩码局部像素坐标 <c>(x, y)</c> 直接索引 A8 覆盖率字节引用。</summary>
        public ref byte this[int x, int y]
        {
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            get
            {
                if ((uint)x >= (uint)mask.Width || (uint)y >= (uint)mask.Height || mask.Coverage is not { } cov)
                    throw new ArgumentOutOfRangeException((uint)x >= (uint)mask.Width ? nameof(x) : nameof(y));
                return ref cov[y * mask.Width + x];
            }
        }
    }
}

/// <summary>
/// 有界的 LRU 字形掩码缓存。条目数与字节数（掩码字节 + 固定开销）都有上限，超出时淘汰最久未用的条目。
/// 不是线程安全的：每个 <see cref="RasterContext"/>（软件后端的每个渲染目标）与每个 GPU 后端各持有自己的实例。
/// </summary>
internal sealed class GlyphCache
{
    public const int DefaultMaxEntries = 8192;
    public const long DefaultMaxBytes = 8L << 20;

    internal readonly struct FaceBucketKey : IEquatable<FaceBucketKey>
    {
        public FaceBucketKey(FontFace face, FontVariation variation, int sizeBucket, GlyphStyle style, int boldBucket)
        {
            Face = face;
            Variation = variation;
            SizeBucket = sizeBucket;
            Style = style;
            BoldBucket = (style & GlyphStyle.SyntheticBold) != 0 ? boldBucket : 0;
        }

        public readonly FontFace Face;
        public readonly FontVariation Variation;
        public readonly int SizeBucket;
        public readonly GlyphStyle Style;
        public readonly int BoldBucket;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static FaceBucketKey From(in GlyphKey key) =>
            new(key.Face, key.Variation, key.SizeBucket, key.Style, key.BoldBucket);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(FaceBucketKey other) =>
            ReferenceEquals(Face, other.Face) && SizeBucket == other.SizeBucket && Style == other.Style
            && BoldBucket == other.BoldBucket && Variation.Equals(other.Variation);

        public override bool Equals(object? obj) => obj is FaceBucketKey other && Equals(other);

        public override int GetHashCode()
        {
            int h = HashCodeCompat.Combine(HashCodeCompat.Combine(KeyHash.Seed, RuntimeHelpers.GetHashCode(Face)),
                SizeBucket, (int)Style | (BoldBucket << 8));
            return Variation.IsDefault ? h : HashCodeCompat.Combine(h, Variation.GetHashCode());
        }
    }

    /// <summary>
    /// 按（字型、变体轴、字号桶、样式、合成加粗桶）组织的低字形序号 O(1) 直映快表：
    /// 覆盖 ASCII / Latin / 常用 UI 字形（glyphId &lt; 512），每条 GlyphRun 只需查表一次，
    /// 热循环内零 GlyphKey 构造、零字典哈希探查。
    /// </summary>
    internal sealed class FaceFastBucket
    {
        public const int FastGlyphLimit = 512;

        public FontFace Face { get; private set; }
        public FontVariation Variation { get; private set; }
        public int SizeBucket { get; private set; }
        public GlyphStyle Style { get; private set; }
        public int BoldBucket { get; private set; }
        public readonly GlyphMask?[] Masks = new GlyphMask?[FastGlyphLimit * GlyphKey.SubpixelSteps];

        // 桶级真 LRU 双向链表（头部为最近使用）
        internal FaceFastBucket? Prev;
        internal FaceFastBucket? Next;

        // 高编号字形（如 CJK）按需分配有界的二级快表：从 256 槽起步，按负载自动倍增至 4096 槽。冲突只退回完整键查找。
        const int InitialHighSlots = 256;
        const int MaxHighSlots = 4096;
        GlyphMask?[]? _high;
        int _highCount;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Index(int glyph, int phase, int mask) => (glyph + phase * 997) & mask;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public GlyphMask? LookupHigh(ushort glyph, int phase)
        {
            var slots = _high;
            if (slots is null) return null;
            var mask = slots[Index(glyph, phase, slots.Length - 1)];
            return mask is not null && mask.Key.Glyph == glyph && mask.Key.SubpixelX == phase ? mask : null;
        }

        // 行实例缓存按完整字形键验证。只有主表淘汰 / 替换才使记录失效；
        // 二级表冲突仅挤掉快速索引，不影响图集与主表中的掩码。
        internal long Revision { get; private set; }

        public void Store(GlyphMask mask)
        {
            var key = mask.Key;
            if (key.Glyph < FastGlyphLimit)
            {
                Masks[(key.Glyph << 2) | key.SubpixelX] = mask;
                return;
            }
            var slots = _high;
            if (slots is null)
            {
                slots = _high = new GlyphMask?[InitialHighSlots];
            }
            else if (_highCount * 4 >= slots.Length * 3 && slots.Length < MaxHighSlots)
            {
                var grown = new GlyphMask?[slots.Length * 2];
                int newMask = grown.Length - 1;
                int count = 0;
                for (int i = 0; i < slots.Length; i++)
                {
                    if (slots[i] is { } existing)
                    {
                        int ni = Index(existing.Key.Glyph, existing.Key.SubpixelX, newMask);
                        if (grown[ni] is null) count++;
                        grown[ni] = existing;
                    }
                }
                slots = _high = grown;
                _highCount = count;
            }
            int idx = Index(key.Glyph, key.SubpixelX, slots.Length - 1);
            if (slots[idx] is null) _highCount++;
            slots[idx] = mask;
        }

        public void Forget(GlyphMask mask)
        {
            Revision++;
            var key = mask.Key;
            if (key.Glyph < FastGlyphLimit)
            {
                int i = (key.Glyph << 2) | key.SubpixelX;
                if (ReferenceEquals(Masks[i], mask)) Masks[i] = null;
                return;
            }
            var slots = _high;
            if (slots is null) return;
            int hi = Index(key.Glyph, key.SubpixelX, slots.Length - 1);
            if (ReferenceEquals(slots[hi], mask))
            {
                slots[hi] = null;
                if (_highCount > 0) _highCount--;
            }
        }

        public FaceFastBucket(in FaceBucketKey key)
        {
            Face = key.Face;
            Variation = key.Variation;
            SizeBucket = key.SizeBucket;
            Style = key.Style;
            BoldBucket = key.BoldBucket;
        }

        internal FaceBucketKey Key => new(Face, Variation, SizeBucket, Style, BoldBucket);

        internal void Reuse(in FaceBucketKey key)
        {
            Array.Clear(Masks, 0, Masks.Length);
            if (_high is not null)
            {
                Array.Clear(_high, 0, _high.Length);
                _highCount = 0;
            }
            Face = key.Face;
            Variation = key.Variation;
            SizeBucket = key.SizeBucket;
            Style = key.Style;
            BoldBucket = key.BoldBucket;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Matches(FontFace face, in FontVariation variation, int sizeBucket, GlyphStyle style, int boldBucket) =>
            ReferenceEquals(Face, face) && SizeBucket == sizeBucket && Style == style
            && BoldBucket == ((style & GlyphStyle.SyntheticBold) != 0 ? boldBucket : 0)
            && Variation.Equals(variation);
    }

    internal const int MaxFastBuckets = 64;

    readonly Dictionary<GlyphKey, GlyphMask> _map = new();
    readonly Dictionary<FaceBucketKey, FaceFastBucket> _bucketMap = new();
    FaceFastBucket? _bucketHead;
    FaceFastBucket? _bucketTail;
    long _bucketGeneration = 1;
    GlyphMask? _head;
    GlyphMask? _tail;

    public GlyphCache(int maxEntries = DefaultMaxEntries, long maxBytes = DefaultMaxBytes)
    {
        if (maxEntries < 1) throw new ArgumentOutOfRangeException(nameof(maxEntries));
        if (maxBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        MaxEntries = maxEntries;
        MaxBytes = maxBytes;
    }

    public int MaxEntries { get; }
    public long MaxBytes { get; private set; }

    /// <summary>动态调整字形缓存字节上限，并立即淘汰最久未用的条目直至满足新上限。</summary>
    public void SetMaxBytes(long maxBytes)
    {
        if (maxBytes <= 0) throw new ArgumentOutOfRangeException(nameof(maxBytes));
        MaxBytes = maxBytes;
        while (Bytes > MaxBytes && _tail is not null)
        {
            Remove(_tail);
            Evictions++;
        }
    }

    public int Count => _map.Count;
    public long Bytes { get; private set; }
    internal int FastBucketCount => _bucketMap.Count;
    internal long BucketGeneration => _bucketGeneration;

    public long Hits { get; private set; }
    public long Misses { get; private set; }
    public long Evictions { get; private set; }

    public FaceFastBucket GetOrCreateBucket(FontFace face, in FontVariation variation, int sizeBucket, GlyphStyle style, int boldBucket)
    {
        if (_bucketHead is { } head && head.Matches(face, variation, sizeBucket, style, boldBucket))
            return head;

        var key = new FaceBucketKey(face, variation, sizeBucket, style, boldBucket);
        if (_bucketMap.TryGetValue(key, out var existing))
        {
            MoveBucketToFront(existing);
            return existing;
        }

        // 不再遍历整条 _head.._tail 字形 LRU 链表做全量回填；未预填的字形在首次 TryGet 命中时 O(1) 惰性回填到当前桶。
        FaceFastBucket bucket;
        if (_bucketMap.Count >= MaxFastBuckets && _bucketTail is { } tail)
        {
            _bucketMap.Remove(tail.Key);
            UnlinkBucket(tail);
            tail.Reuse(in key);
            _bucketGeneration++;
            bucket = tail;
        }
        else
        {
            bucket = new FaceFastBucket(in key);
        }

        _bucketMap.Add(key, bucket);
        bucket.Prev = null;
        bucket.Next = _bucketHead;
        if (_bucketHead is not null) _bucketHead.Prev = bucket;
        _bucketHead = bucket;
        _bucketTail ??= bucket;
        return bucket;
    }

    void MoveBucketToFront(FaceFastBucket b)
    {
        if (ReferenceEquals(_bucketHead, b)) return;
        UnlinkBucket(b);
        b.Prev = null;
        b.Next = _bucketHead;
        if (_bucketHead is not null) _bucketHead.Prev = b;
        _bucketHead = b;
        _bucketTail ??= b;
    }

    void UnlinkBucket(FaceFastBucket b)
    {
        if (b.Prev is not null) b.Prev.Next = b.Next; else _bucketHead = b.Next;
        if (b.Next is not null) b.Next.Prev = b.Prev; else _bucketTail = b.Prev;
        b.Prev = b.Next = null;
    }

    long _touchEpoch = 1;

    /// <summary>推进命中去重世代（每帧开始或淘汰发生时调用）：同一世代内重复命中同一字形无需反复改写 LRU 链表。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void NextEpoch() => _touchEpoch++;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RecordFastHit(GlyphMask mask)
    {
        Hits++;
        if (mask.LastTouchEpoch != _touchEpoch)
        {
            mask.LastTouchEpoch = _touchEpoch;
            MoveToFront(mask);
        }
    }

    // 高编号字形的直接映射表可能发生碰撞。先探测主表，确认图集槽可用后再记账，避免回退时重复计数。
    internal GlyphMask? PeekHigh(FaceFastBucket bucket, ushort glyph, int phase)
    {
        var key = new GlyphKey(bucket.Face, bucket.Variation, glyph, bucket.SizeBucket,
            (byte)phase, bucket.Style, bucket.BoldBucket);
        return _map.TryGetValue(key, out var mask) ? mask : null;
    }

    // 主表命中总是提升至链首，包括同一帧内重复发生的冲突，保持常规路径的淘汰顺序。
    internal void RecordLookupHit(GlyphMask mask)
    {
        Hits++;
        mask.LastTouchEpoch = _touchEpoch;
        MoveToFront(mask);
    }

    public bool TryGet(in GlyphKey key, out GlyphMask mask)
    {
        if (_map.TryGetValue(key, out var found))
        {
            RecordLookupHit(found);
            mask = found;
            return true;
        }
        Misses++;
        mask = null!;
        return false;
    }

    /// <summary>加入（或替换）一个掩码并按预算淘汰；刚加入的条目本身不会被淘汰。</summary>
    public void Add(GlyphMask mask)
    {
        if (_map.TryGetValue(mask.Key, out var old)) Remove(old);
        _map.Add(mask.Key, mask);
        if (_bucketMap.Count > 0 && _bucketMap.TryGetValue(FaceBucketKey.From(mask.Key), out var bucket))
            bucket.Store(mask);
        Bytes += mask.Bytes;
        mask.LastTouchEpoch = _touchEpoch;
        mask.Prev = null;
        mask.Next = _head;
        if (_head is not null) _head.Prev = mask;
        _head = mask;
        _tail ??= mask;

        if (_map.Count > MaxEntries || Bytes > MaxBytes)
        {
            _touchEpoch++;
            while ((_map.Count > MaxEntries || Bytes > MaxBytes) && _tail is not null && _tail != mask)
            {
                Remove(_tail);
                Evictions++;
            }
        }
    }

    public void Clear()
    {
        _map.Clear();
        _bucketMap.Clear();
        _bucketHead = _bucketTail = null;
        _bucketGeneration++;
        _head = _tail = null;
        Bytes = 0;
    }

    /// <summary>清空已失效的图集槽位引用，防止淘汰/销毁的 <see cref="Gpu.Atlas.AtlasPage"/> 对象继续被字形缓存强引用。</summary>
    internal void ClearInvalidSlots()
    {
        for (var m = _head; m is not null; m = m.Next)
            if (m.Slot.Page is not null && !m.Slot.IsValid) m.Slot = default;
    }

    void Remove(GlyphMask m)
    {
        _map.Remove(m.Key);
        if (_bucketMap.Count > 0 && _bucketMap.TryGetValue(FaceBucketKey.From(m.Key), out var bucket))
            bucket.Forget(m);
        Bytes -= m.Bytes;
        Unlink(m);
    }

    void Unlink(GlyphMask m)
    {
        if (m.Prev is not null) m.Prev.Next = m.Next; else _head = m.Next;
        if (m.Next is not null) m.Next.Prev = m.Prev; else _tail = m.Prev;
        m.Prev = m.Next = null;
    }

    void MoveToFront(GlyphMask m)
    {
        if (_head == m) return;
        Unlink(m);
        m.Next = _head;
        if (_head is not null) _head.Prev = m;
        _head = m;
        _tail ??= m;
    }
}
