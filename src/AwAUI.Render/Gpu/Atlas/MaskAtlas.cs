using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Atlas;

/// <summary>
/// A8 覆盖率图集（design/03「图集」）：字形、路径掩码与裁剪蒙版共用。
/// 每页一张 R8 纹理 + CPU 端影子副本 + 天际线装箱；写入只改影子副本并扩大脏矩形，帧编码时每页上传一次脏区。
/// <para>
/// 淘汰按页进行（LRU）：页满时先开新页（不超过 <see cref="MaxPages"/>），否则清空最久未用、且本帧没有用到的一页，
/// 其上的全部条目随页的代数（<see cref="AtlasPage.Generation"/>）一起失效。本帧用到的条目永远不会被淘汰：
/// 所有页都在本帧用到时临时多开一页，之后的帧里优先回收。比页还大的条目放进只存活一帧的专用页。
/// </para>
/// </summary>
internal sealed class MaskAtlas : IDisposable
{
    // 1024×1024 单页（1 MB GPU + 1 MB CPU 影子）足以容纳千余字形与图标，且将 4 页峰值占用从 32 MB 降至 8 MB；
    // 超过单页尺寸的超大路径仍自动走单帧专用页。
    public const int DefaultPageSize = 1024;
    public const int DefaultMaxPages = 4;

    // 小窗口常只用几十个字形。首页先分配 64 行，装不下时一次扩至常规尺寸，避免拆批。
    const int InitialPageRows = 64;

    /// <summary>
    /// 每帧在常规页之外（专用页 + 超出上限的临时页）最多分配的字节数。超出时分配失败，调用方跳过该绘制并上报降级：
    /// 一帧里本帧用到的掩码都不能被淘汰，没有这个上限，恶意构造的内容（大量互不相同的大路径）可以让显存无界增长。
    /// </summary>
    public const long DefaultFrameOverflowBudget = 256L << 20;

    /// <summary>超出单页尺寸的静态大裁剪掩码（如 2× HiDPI 宽容器嵌套圆角裁剪）跨帧复用的专用页上限。</summary>
    const int MaxCachedLargePages = 8;
    const long MaxCachedLargeTotalBytes = 24L << 20;
    const int CachedLargeEvictFrames = 8;

    /// <summary>动态大路径临时专用页的 GPU 纹理复用池上限：避免每帧反复 vkAllocateMemory / CreateTexture2D 造成编码尖峰。</summary>
    const int MaxPooledTransientPages = 64;
    const long MaxPooledTransientBytes = 16L << 20;
    const int TransientPoolEvictFrames = 24;

    readonly GpuDevice? _device;
    readonly GpuTextureFormat _format;
    readonly int _bytesPerPixel;
    readonly List<AtlasPage> _pages = new();
    readonly List<AtlasPage> _cachedLarge = new();
    readonly List<AtlasPage> _transient = new();
    readonly List<AtlasPage> _transientPool = new();
    long _cachedLargeBytes;
    long _transientPoolBytes;
    long _frame;
    long _retainSince = long.MaxValue;

    /// <param name="device">为 null 时不创建纹理（单元测试只检验装箱与淘汰逻辑）。</param>
    public MaskAtlas(GpuDevice? device, int pageSize = DefaultPageSize, int maxPages = DefaultMaxPages, long frameOverflowBudget = DefaultFrameOverflowBudget, GpuTextureFormat format = GpuTextureFormat.R8Unorm)
    {
        if (pageSize < 16) throw new ArgumentOutOfRangeException(nameof(pageSize));
        if (maxPages < 1) throw new ArgumentOutOfRangeException(nameof(maxPages));
        if (format is not (GpuTextureFormat.R8Unorm or GpuTextureFormat.Rgba8Unorm))
            throw new ArgumentOutOfRangeException(nameof(format));
        _device = device;
        _format = format;
        _bytesPerPixel = GpuTexture.BytesPerPixel(format);
        PageSize = pageSize;
        MaxPages = maxPages;
        FrameOverflowBudget = frameOverflowBudget;
    }

    public GpuTextureFormat Format => _format;
    public int BytesPerPixel => _bytesPerPixel;

    public int PageSize { get; }
    public int MaxPages { get; }
    public long FrameOverflowBudget { get; }

    /// <summary>本帧在常规页之外已分配的字节数。</summary>
    public long FrameOverflowBytes { get; private set; }

    public IReadOnlyList<AtlasPage> Pages => _pages;
    public int CachedLargePageCount => _cachedLarge.Count;
    public int TransientPageCount => _transient.Count;
    public long Frame => _frame;

    /// <summary>累计被清空的页数（诊断用）。</summary>
    public long Evictions { get; private set; }

    /// <param name="retainSince">
    /// 上一次整帧的帧号：之后都是只重放受损区域的局部帧，从那一帧起用过的页仍对应画面上的内容，不能因为局部帧没有碰到就回收。
    /// 默认每帧都是整帧。
    /// </param>
    public void BeginFrame(long frame, long retainSince = long.MaxValue)
    {
        _frame = frame;
        _retainSince = retainSince;
        FrameOverflowBytes = 0;
        foreach (var page in _pages) page.RetainSince = retainSince;
        // 回收超过 N 帧未再命中的超大缓存专用页，避免窗口尺寸变化后遗留旧尺寸纹理
        for (int i = _cachedLarge.Count - 1; i >= 0; i--)
        {
            var page = _cachedLarge[i];
            if (page.LastUsed < retainSince && frame - page.LastUsed > CachedLargeEvictFrames)
            {
                _cachedLargeBytes -= (long)page.Width * page.Height * page.BytesPerPixel;
                page.Invalidate();
                page.Dispose();
                _cachedLarge.RemoveAt(i);
                Evictions++;
            }
        }
        // 回收长期未复用的临时专用页纹理
        for (int i = _transientPool.Count - 1; i >= 0; i--)
        {
            var page = _transientPool[i];
            if (frame - page.LastUsed > TransientPoolEvictFrames)
            {
                _transientPoolBytes -= (long)page.Width * page.Height * page.BytesPerPixel;
                page.Dispose();
                _transientPool.RemoveAt(i);
            }
        }
        // 上一帧临时多开的页：超出上限的部分回收最久未用的
        while (_pages.Count > MaxPages)
        {
            int oldest = -1;
            for (int i = 0; i < _pages.Count; i++)
                if (_pages[i].LastUsed < frame && (oldest < 0 || _pages[i].LastUsed < _pages[oldest].LastUsed)) oldest = i;
            if (oldest < 0) break;
            _pages[oldest].Invalidate();
            _pages[oldest].Dispose();
            _pages.RemoveAt(oldest);
            Evictions++;
        }
    }

    /// <summary>
    /// 分配一块 width × height 的区域，内容由调用方经 <see cref="AtlasSlot.Page"/> 的影子副本写入。
    /// 超出本帧的额外预算（<see cref="FrameOverflowBudget"/>）时返回 false。
    /// </summary>
    public bool TryAllocate(int width, int height, out AtlasSlot slot)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (width > PageSize || height > PageSize) return TryAllocateTransient(width, height, out slot);

        for (int i = _pages.Count - 1; i >= 0; i--)
            if (TryPack(_pages[i], width, height, out slot)) return true;

        AtlasPage page;
        if (_pages.Count < MaxPages)
        {
            page = AddPage(height);
        }
        else if (OldestEvictable() is { } oldest)
        {
            page = oldest;
            page.Invalidate();
            if (!page.CanOverwriteTextureInPlace()) page.RetireTextureForOverwrite();
            Evictions++;
        }
        else
        {
            // 本帧用满全部页：临时超出上限（计入本帧预算）
            long bytes = (long)PageSize * PageSize * _bytesPerPixel;
            if (FrameOverflowBytes + bytes > FrameOverflowBudget)
            {
                slot = default;
                return false;
            }
            FrameOverflowBytes += bytes;
            page = AddPage(height);
        }
        if (!TryPack(page, width, height, out slot))
            throw new InvalidOperationException("A fresh atlas page could not hold the allocation.");
        return true;
    }

    /// <summary>
    /// 淘汰对象：本帧没有用到的页中，上一次使用时「被用到的字节」最少的一页（同样多时取最久未用的）。
    /// 动画内容每帧生成新掩码，旧掩码成为垃圾：按存活量而不是按时间挑选，能保住每帧都在用的静态条目所在的页。
    /// </summary>
    AtlasPage? OldestEvictable()
    {
        AtlasPage? best = null;
        long bestLive = 0;
        foreach (var p in _pages)
        {
            if (p.LastUsed >= _frame) continue;
            // 上一帧（局部帧则为上一次整帧以来）没有用到的页，存活量视为 0
            long live = p.LastUsed == _frame - 1 || p.LastUsed >= _retainSince ? p.LiveBytes : 0;
            if (best is null || live < bestLive || live == bestLive && p.LastUsed < best.LastUsed)
            {
                best = p;
                bestLive = live;
            }
        }
        return best;
    }

    AtlasPage AddPage(int firstHeight)
    {
        int rows = _pages.Count == 0 && PageSize >= 512 && firstHeight <= InitialPageRows ? InitialPageRows : PageSize;
        var page = new AtlasPage(_device, PageSize, rows, _pages.Count, transient: false, _format) { RetainSince = _retainSince };
        _pages.Add(page);
        return page;
    }

    bool TryPack(AtlasPage page, int width, int height, out AtlasSlot slot)
    {
        bool packed = page.Packer.TryPack(width, height, out int x, out int y);
        if (!packed && page.Height < PageSize)
        {
            page.GrowHeight(PageSize);
            packed = page.Packer.TryPack(width, height, out x, out y);
        }
        if (!packed)
        {
            slot = default;
            return false;
        }
        slot = new AtlasSlot(page, x, y, width, height);
        slot.Touch(_frame);
        return true;
    }

    bool TryAllocateTransient(int width, int height, out AtlasSlot slot)
    {
        int w = AlignTransient(width), h = AlignTransient(height);
        long bytes = (long)w * h * _bytesPerPixel;
        if (FrameOverflowBytes + bytes > FrameOverflowBudget || _device is not null && Math.Max(w, h) > _device.Capabilities.MaxTextureSize)
        {
            slot = default;
            return false;
        }
        FrameOverflowBytes += bytes;

        AtlasPage? page = null;
        // FIFO 轮转复用同桶尺寸的临时专用页，兼顾多帧在途流水线并行并消除每帧 CreateTexture / vkAllocateMemory。
        for (int i = 0; i < _transientPool.Count; i++)
        {
            var candidate = _transientPool[i];
            if (candidate.Width == w && candidate.Height == h && candidate.CanOverwriteTextureInPlace())
            {
                _transientPool.RemoveAt(i);
                _transientPoolBytes -= bytes;
                page = candidate;
                break;
            }
        }
        page ??= new AtlasPage(_device, w, h, -1, transient: true, _format);
        page.Touch(_frame, bytes);
        _transient.Add(page);
        page.Packer.TryPack(width, height, out _, out _);
        slot = new AtlasSlot(page, 0, 0, width, height);
        return true;
    }

    /// <summary>
    /// 为超出常规页尺寸的大静态掩码（例如 HiDPI 下宽容器的嵌套圆角裁剪）分配跨帧复用的专用页，
    /// 避免每滚动一帧反复创建/销毁临时 GPU 纹理与大块 CPU 影子缓冲。缓存满时自动淘汰最久未用页或回退到单帧专用页。
    /// </summary>
    public bool TryAllocateCachedLarge(int width, int height, out AtlasSlot slot)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (width <= PageSize && height <= PageSize) return TryAllocate(width, height, out slot);

        int w = Align(width), h = Align(height);
        long bytes = (long)w * h * _bytesPerPixel;
        if (_device is not null && Math.Max(w, h) > _device.Capabilities.MaxTextureSize)
        {
            slot = default;
            return false;
        }
        if (bytes > MaxCachedLargeTotalBytes)
        {
            return TryAllocateTransient(width, height, out slot);
        }

        while (_cachedLarge.Count >= MaxCachedLargePages || _cachedLargeBytes + bytes > MaxCachedLargeTotalBytes)
        {
            int oldest = -1;
            for (int i = 0; i < _cachedLarge.Count; i++)
            {
                if (_cachedLarge[i].LastUsed < _frame && (oldest < 0 || _cachedLarge[i].LastUsed < _cachedLarge[oldest].LastUsed))
                    oldest = i;
            }
            if (oldest < 0)
            {
                return TryAllocateTransient(width, height, out slot);
            }
            var evicted = _cachedLarge[oldest];
            _cachedLargeBytes -= (long)evicted.Width * evicted.Height * evicted.BytesPerPixel;
            evicted.Invalidate();
            evicted.Dispose();
            _cachedLarge.RemoveAt(oldest);
            Evictions++;
        }

        var page = new AtlasPage(_device, w, h, -2, transient: false, _format);
        page.Touch(_frame, bytes);
        _cachedLarge.Add(page);
        _cachedLargeBytes += bytes;
        page.Packer.TryPack(width, height, out _, out _);
        slot = new AtlasSlot(page, 0, 0, width, height);
        return true;
    }

    /// <summary>
    /// 为已知会跨帧重复的大路径掩码分配专用页，只使用 <see cref="TryAllocateCachedLarge"/> 尚未占用的额度：不淘汰任何页，
    /// 额度不足时返回 false（调用方改用单帧专用页）。静态大路径总量超过上限时，互相淘汰会让每帧都重建纹理，比不缓存更慢。
    /// </summary>
    public bool TryAllocateSpareLarge(int width, int height, out AtlasSlot slot)
    {
        slot = default;
        if (width <= PageSize && height <= PageSize) return false;
        int w = Align(width), h = Align(height);
        if (_cachedLarge.Count >= MaxCachedLargePages || _cachedLargeBytes + (long)w * h * _bytesPerPixel > MaxCachedLargeTotalBytes) return false;
        return TryAllocateCachedLarge(width, height, out slot);
    }

    static int Align(int v) => (v + 63) & ~63;

    static int AlignTransient(int v)
    {
        if (v <= 512) return (v + 63) & ~63;
        if (v <= 1024) return (v + 127) & ~127;
        return (v + 255) & ~255;
    }

    /// <summary>上传本帧的脏区（在任何渲染通道之前调用）。</summary>
    public void Upload(GpuCommandList commands, ref long uploadedBytes)
    {
        foreach (var p in _pages) p.Upload(commands, ref uploadedBytes);
        foreach (var p in _cachedLarge) p.Upload(commands, ref uploadedBytes);
        foreach (var p in _transient) p.Upload(commands, ref uploadedBytes);
    }

    /// <summary>帧结束：失效专用页并归还纹理池以便后续帧复用（超预算或无设备时立即释放）。</summary>
    public void EndFrame()
    {
        foreach (var p in _transient)
        {
            p.Invalidate();
            long bytes = (long)p.Width * p.Height * p.BytesPerPixel;
            if (_device is not null
                && _transientPool.Count < MaxPooledTransientPages
                && _transientPoolBytes + bytes <= MaxPooledTransientBytes)
            {
                _transientPool.Add(p);
                _transientPoolBytes += bytes;
            }
            else
            {
                p.Dispose();
            }
        }
        _transient.Clear();
    }

    /// <summary>回收临时专用页池与大裁剪缓存页；<paramref name="aggressive"/> 为 <c>true</c> 时全部释放（常规字形页保留）。</summary>
    public void Trim(bool aggressive)
    {
        if (aggressive)
        {
            for (int i = 0; i < _cachedLarge.Count; i++)
            {
                var p = _cachedLarge[i];
                p.Invalidate();
                p.Dispose();
                Evictions++;
            }
            _cachedLarge.Clear();
            _cachedLargeBytes = 0;

            for (int i = 0; i < _transientPool.Count; i++)
            {
                var p = _transientPool[i];
                p.Invalidate();
                p.Dispose();
            }
            _transientPool.Clear();
            _transientPoolBytes = 0;
            AtlasPage.ClearShadowPool();
            return;
        }

        for (int i = _cachedLarge.Count - 1; i >= 0; i--)
        {
            var page = _cachedLarge[i];
            if (page.LastUsed < _retainSince && _frame - page.LastUsed > CachedLargeEvictFrames)
            {
                _cachedLargeBytes -= (long)page.Width * page.Height * page.BytesPerPixel;
                page.Invalidate();
                page.Dispose();
                _cachedLarge.RemoveAt(i);
                Evictions++;
            }
        }
        for (int i = _transientPool.Count - 1; i >= 0; i--)
        {
            var page = _transientPool[i];
            if (_frame - page.LastUsed >= 4)
            {
                _transientPoolBytes -= (long)page.Width * page.Height * page.BytesPerPixel;
                page.Dispose();
                _transientPool.RemoveAt(i);
            }
        }
    }

    /// <summary>设备丢失：丢弃全部页，条目随代数失效后按需重建。</summary>
    public void Clear()
    {
        foreach (var p in _pages) { p.Invalidate(); p.Dispose(); }
        _pages.Clear();
        foreach (var p in _cachedLarge) { p.Invalidate(); p.Dispose(); }
        _cachedLarge.Clear();
        _cachedLargeBytes = 0;
        foreach (var p in _transient) { p.Invalidate(); p.Dispose(); }
        _transient.Clear();
        foreach (var p in _transientPool) { p.Invalidate(); p.Dispose(); }
        _transientPool.Clear();
        _transientPoolBytes = 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Dispose() => Clear();
}

/// <summary>图集中的一页。</summary>
internal sealed class AtlasPage : IDisposable
{
    /// <summary>常规与大裁剪图集页（单块 ≤ 2 MiB、总驻留 ≤ 4 MiB）影子副本的有界缓冲池：销毁时归还复用，并在 <c>TrimMemory(aggressive: true)</c> 时一键清空。</summary>
    const int MaxPooledShadowBytes = 2 << 20;
    const long MaxPooledShadowTotalBytes = 4L << 20;
    const int MaxDirtyRects = 64;
    static readonly BoundedBufferPool<byte> s_shadowPool = new(
        maxArrayLength: MaxPooledShadowBytes,
        maxTotalBytes: MaxPooledShadowTotalBytes,
        maxArraysPerBucket: 4);

    internal static void ClearShadowPool() => s_shadowPool.Clear();
    internal static long ShadowPoolBytes => s_shadowPool.PooledBytes;

    readonly GpuDevice? _device;
    readonly int _uploadCallCost;
    readonly List<PixelRect> _dirtyRects = new(16);
    GpuTexture? _texture;
    PixelRect _dirty;

    public AtlasPage(GpuDevice? device, int width, int height, int index, bool transient, GpuTextureFormat format = GpuTextureFormat.R8Unorm)
    {
        _device = device;
        _uploadCallCost = device?.TextureUploadCallCost ?? 2048;
        Width = width;
        Index = index;
        IsTransient = transient;
        Format = format;
        BytesPerPixel = GpuTexture.BytesPerPixel(format);
        RowBytes = width * BytesPerPixel;
        Shadow = s_shadowPool.Rent(checked(RowBytes * height));
        Packer = new SkylinePacker(width, height);
    }

    public int Width { get; }
    public int Height => Packer.Height;
    public int Index { get; }
    public bool IsTransient { get; }
    public GpuTextureFormat Format { get; }
    public int BytesPerPixel { get; }
    public int RowBytes { get; }

    /// <summary>CPU 端的完整副本（行距 = <see cref="Width"/>）；页销毁后置空以释放大数组。</summary>
    public byte[] Shadow { get; private set; }

    public SkylinePacker Packer { get; }

    /// <summary>纹理按整数纹素寻址。纵向扩容不改变任何槽的坐标、行距与代数。</summary>
    internal void GrowHeight(int height)
    {
        var old = Shadow;
        int rows = Height;
        var larger = s_shadowPool.Rent(checked(RowBytes * height));
        old.AsSpan(0, RowBytes * rows).CopyTo(larger);
        Packer.GrowHeight(height);
        Shadow = larger;
        s_shadowPool.Return(old);
        if (_texture is not null)
        {
            // 旧纹理由在途帧保活。新纹理在上传时创建，需要补传之前帧已提交过的行。
            RetireTextureForOverwrite();
            MarkDirty(new PixelRect(0, 0, Width, rows));
        }
    }

    /// <summary>每次清空加一；条目记录分配时的代数，不相等即失效。</summary>
    public int Generation { get; private set; }

    public long LastUsed { get; private set; } = -1;

    long _touchedBytes;
    long _retainedBytes;

    /// <summary>见 <see cref="MaskAtlas.BeginFrame"/>。</summary>
    internal long RetainSince { get; set; } = long.MaxValue;

    /// <summary>
    /// 最近一次被使用的那一帧里，本页被用到的字节数（同一区域重复使用会重复计数，只作为淘汰的启发值）。
    /// 局部帧只碰到页里的一小部分，此时取上一次整帧以来用量最大的一帧。
    /// </summary>
    public long LiveBytes => Math.Max(_touchedBytes, _retainedBytes);

    /// <summary>记录本页在 <paramref name="frame"/> 被使用了 <paramref name="bytes"/> 字节。</summary>
    public void Touch(long frame, long bytes)
    {
        if (LastUsed != frame)
        {
            _retainedBytes = LastUsed >= RetainSince ? LiveBytes : 0;
            LastUsed = frame;
            _touchedBytes = 0;
        }
        _touchedBytes += bytes;
    }

    public PixelRect Dirty => _dirty;

    public GpuTexture Texture => _texture ??= _device?.CreateTexture(new GpuTextureDesc(Width, Height, Format, GpuTextureUsage.Sampled,
        Format == GpuTextureFormat.Rgba8Unorm ? "AwAUI LCD mask atlas" : "AwAUI mask atlas"))
                                             ?? throw new InvalidOperationException("The atlas has no device.");

    /// <summary>共享纹理的 CPU 写不经过命令队列；设备确认没有仍在读取它的在途提交时才允许原地覆盖。</summary>
    internal bool CanOverwriteTextureInPlace() =>
        _texture is null || _device is null || !_device.IsTextureInUse(_texture);

    /// <summary>页内容要整体重置但旧纹理仍可能被在途帧采样时，改为懒创建一张新纹理；旧纹理由原命令缓冲保活到完成。</summary>
    internal void RetireTextureForOverwrite()
    {
        _texture?.Dispose();
        _texture = null;
    }

    public void MarkDirty(PixelRect r)
    {
        if (r.IsEmpty) return;
        _dirty = _dirty.Union(r);
        long rArea = (long)r.Width * r.Height;
        for (int i = _dirtyRects.Count - 1; i >= 0; i--)
        {
            var prev = _dirtyRects[i];
            var u = prev.Union(r);
            long uArea = (long)u.Width * u.Height;
            long prevArea = (long)prev.Width * prev.Height;
            if (uArea <= prevArea + rArea + _uploadCallCost)
            {
                _dirtyRects[i] = u;
                return;
            }
        }
        if (_dirtyRects.Count < MaxDirtyRects)
        {
            _dirtyRects.Add(r);
            return;
        }
        // 超出小矩形上限时合并进增量浪费最小的现有矩形
        int bestIdx = 0;
        long bestWaste = long.MaxValue;
        PixelRect bestUnion = default;
        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            var prev = _dirtyRects[i];
            var u = prev.Union(r);
            long waste = (long)u.Width * u.Height - ((long)prev.Width * prev.Height + rArea);
            if (waste < bestWaste)
            {
                bestWaste = waste;
                bestIdx = i;
                bestUnion = u;
            }
        }
        _dirtyRects[bestIdx] = bestUnion;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Invalidate()
    {
        Generation++;
        Packer.Reset();
        _touchedBytes = 0;
        _dirty = default;
        _dirtyRects.Clear();
    }

    public void Upload(GpuCommandList commands, ref long uploadedBytes)
    {
        if (_dirty.IsEmpty || Shadow.Length == 0) return;
        var tex = Texture;
        int bpp = BytesPerPixel;
        int rowBytes = RowBytes;
        if (_dirtyRects.Count <= 1)
        {
            var d = _dirtyRects.Count == 1 ? _dirtyRects[0] : _dirty;
            _dirty = default;
            _dirtyRects.Clear();
            commands.UploadTextureImmediate(tex, d, new ReadOnlySpan<byte>(Shadow, d.Y * rowBytes + d.X * bpp, (d.Height - 1) * rowBytes + d.Width * bpp), rowBytes);
            uploadedBytes += (long)d.Width * d.Height * bpp;
            return;
        }
        for (int i = 0; i < _dirtyRects.Count; i++)
        {
            var d = _dirtyRects[i];
            if (d.IsEmpty) continue;
            commands.UploadTextureImmediate(tex, d, new ReadOnlySpan<byte>(Shadow, d.Y * rowBytes + d.X * bpp, (d.Height - 1) * rowBytes + d.Width * bpp), rowBytes);
            uploadedBytes += (long)d.Width * d.Height * bpp;
        }
        _dirty = default;
        _dirtyRects.Clear();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public void Dispose()
    {
        _texture?.Dispose();
        _texture = null;
        _dirty = default;
        _dirtyRects.Clear();
        var shadow = Shadow;
        if (shadow.Length > 0)
        {
            Shadow = Array.Empty<byte>();
            s_shadowPool.Return(shadow);
        }
        Packer.Clear();
    }
}

/// <summary>图集中的一块区域。页被清空后失效（<see cref="IsValid"/>）。</summary>
internal readonly struct AtlasSlot
{
    public AtlasSlot(AtlasPage page, int x, int y, int width, int height)
    {
        Page = page;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        Generation = page.Generation;
    }

    public AtlasPage Page { get; }
    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }
    public int Generation { get; }

    public bool IsValid => Page is not null && Page.Generation == Generation;

    /// <summary>影子副本中本区域左上角的字节下标；行距为 <see cref="AtlasPage.RowBytes"/>。</summary>
    public int Offset => Y * Page.Width + X;
    public int ByteOffset => Y * Page.RowBytes + X * Page.BytesPerPixel;

    /// <summary>本帧用到了这块区域：所在页本帧不会被淘汰。</summary>
    public void Touch(long frame) => Page.Touch(frame, (long)Width * Height * Page.BytesPerPixel);

    /// <summary>写入完成，标记待上传。</summary>
    public void Commit() => Page.MarkDirty(new PixelRect(X, Y, Width, Height));

    /// <summary>清零本区域（光栅器只写有覆盖的行）。</summary>
    public void Clear()
    {
        var s = Page.Shadow;
        int bpp = Page.BytesPerPixel;
        int rowBytes = Page.RowBytes;
        int spanBytes = Width * bpp;
        int start = ByteOffset;
        for (int y = 0; y < Height; y++) Array.Clear(s, start + y * rowBytes, spanBytes);
    }
}

internal static class AtlasPageExtensions
{
    extension(AtlasPage page)
    {
        /// <summary>按图集页像素坐标 <c>(x, y)</c> 直接索引影子缓冲字节引用。</summary>
        public ref byte this[int x, int y]
        {
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            get
            {
                if ((uint)x >= (uint)page.Width || (uint)y >= (uint)page.Height)
                    throw new ArgumentOutOfRangeException((uint)x >= (uint)page.Width ? nameof(x) : nameof(y));
                return ref page.Shadow[y * page.Width + x];
            }
        }
    }
}
