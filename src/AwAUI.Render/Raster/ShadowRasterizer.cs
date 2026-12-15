using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// 盒阴影（<see cref="DrawOp.DrawBoxShadow"/>）的覆盖率蒙版：形状覆盖率 → 高斯模糊 → 挖掉 / 乘上原始形状。
/// 软件后端直接用它合成；GPU 后端在解析阴影不适用（旋转、错切、翻转）时用它生成 A8 掩码。单一实现，两边结果一致。
/// <para>
/// 界限：σ 不超过 <see cref="MaxShadowSigma"/>；全分辨率工作区超过 <see cref="MaxShadowWorkPixels"/> 时改为在 1/k 分辨率上
/// 直接光栅化与模糊（内存与 σ 无关）。非有限的偏移、模糊或扩展量使阴影被忽略。
/// </para>
/// </summary>
internal sealed class ShadowRasterizer
{
    /// <summary>σ 的上限（设备像素）。更大的模糊在视觉上已与完全弥散无异；不设上限时外扩量 3σ 会让整数坐标溢出。</summary>
    public const float MaxShadowSigma = 4096;

    /// <summary>全分辨率工作区的像素上限；超过时（大 σ 的巨大外扩）改为直接在低分辨率上光栅化与模糊，内存与 σ 无关。</summary>
    public const long MaxShadowWorkPixels = 4_000_000;

    /// <summary>测试用：覆盖当前线程的工作区像素上限（比较低分辨率路径与全分辨率路径）。</summary>
    [ThreadStatic] internal static long? WorkPixelsOverride;

    readonly Rasterizer _rasterizer;
    readonly PolyList _scratch = new();
    // 阴影形状与模糊形状同时存活：各用一个可复用构建器，避免每个阴影分配两份路径数组。
    readonly PathBuilder _boxScratch = new();
    readonly PathBuilder _blurredScratch = new();

    public ShadowRasterizer(Rasterizer rasterizer, MaskCache? cache = null)
    {
        _rasterizer = rasterizer;
        _cache = cache ?? new MaskCache();
    }

    public void ClearCache() => _cache.Clear();

    // ---------------------------------------------------------------- 结果缓存

    /// <summary>
    /// 缓存的蒙版总量上限（浮点数个数，约 16 MB）。超过上限的单个蒙版不缓存；放不下时淘汰最久未用的项。
    /// 缓存的蒙版由多次 <see cref="Compute"/> 共享，调用方只读。
    /// <para>
    /// 蒙版大小随设备像素面积增长：高 DPI（2x）下一张卡片阴影就有几十万像素，4 MB 只放得下两三张，
    /// 一次重绘里阴影超过这个数量时每帧都会全部重算（缓存抖动）。上限按「高 DPI 下一屏的几张卡片」取值，
    /// 常规 DPI 的实际占用仍只与阴影数量成正比。
    /// </para>
    /// </summary>
    internal const int MaxCachedFloats = 1 << 22;
    const int MaxCacheEntries = 64;

    internal readonly struct CacheKey : IEquatable<CacheKey>
    {
        readonly RoundRect _shape;
        readonly float _offsetX, _offsetY, _blur, _spread;
        readonly int _inset;
        readonly Matrix3x2 _ctm;
        readonly PixelRect _window;
        readonly long _workPixels;

        public CacheKey(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect window, long workPixels)
        {
            _shape = c.Shape;
            _offsetX = c.OffsetX; _offsetY = c.OffsetY; _blur = c.Blur; _spread = c.Spread;
            _inset = c.Inset;
            _ctm = ctm;
            _window = window;
            _workPixels = workPixels;
            _hash = HashCodeCompat.Combine(_shape.GetHashCode(), _blur.GetHashCode(), _ctm.GetHashCode(), _window.GetHashCode());
        }

        internal readonly int _hash;

        public bool Equals(CacheKey o) =>
            _hash == o._hash && _shape.Equals(o._shape) && _offsetX == o._offsetX && _offsetY == o._offsetY && _blur == o._blur && _spread == o._spread
            && _inset == o._inset && _ctm == o._ctm && _window.Equals(o._window) && _workPixels == o._workPixels;

        public override bool Equals(object? obj) => obj is CacheKey o && Equals(o);
        public override int GetHashCode() => _hash;
    }

    /// <summary>
    /// 蒙版缓存的存储。可以由多个 <see cref="ShadowRasterizer"/> 共享（并行分条带光栅的各个工作上下文，见 <see cref="RasterContext"/>）：
    /// 访问加锁；缓存的蒙版写入之后不再修改，可以跨线程只读。同一键并发未命中时通过 <c>_inFlight</c> 去重，
    /// 避免多个条带工作线程同时重复分配并模糊同一份大阴影。
    /// </summary>
    internal sealed class MaskCache
    {
        sealed class Entry
        {
            public CacheKey Key;
            public float[] Mask = Array.Empty<float>();
            public PixelRect MaskRect, OutRect;
            public long LastUsed;
        }

        readonly System.Collections.Generic.List<Entry> _entries = new();
        readonly System.Collections.Generic.HashSet<CacheKey> _inFlight = new();
        readonly int _maxFloats;
        long _clock;
        int _floats;

        public MaskCache(int maxFloats = MaxCachedFloats) => _maxFloats = Math.Max(0, maxFloats);

        /// <summary>当前缓存的蒙版总量（浮点数个数）。</summary>
        public int CachedFloats
        {
            get { lock (_entries) return _floats; }
        }

        public bool TryGetOrBegin(in CacheKey key, PixelRect outRect, out float[] mask, out PixelRect maskRect)
        {
            lock (_entries)
            {
                while (true)
                {
                    for (int i = 0; i < _entries.Count; i++)
                    {
                        var e = _entries[i];
                        if (e.Key._hash != key._hash || !e.Key.Equals(key)) continue;
                        var o = e.OutRect;
                        if (outRect.X < o.X || outRect.Y < o.Y || outRect.Right > o.Right || outRect.Bottom > o.Bottom) break;
                        e.LastUsed = ++_clock;
                        mask = e.Mask;
                        maskRect = e.MaskRect;
                        return true;
                    }
                    if (!_inFlight.Contains(key))
                    {
                        _inFlight.Add(key);
                        break;
                    }
                    System.Threading.Monitor.Wait(_entries);
                }
            }
            mask = Array.Empty<float>();
            maskRect = default;
            return false;
        }

        public void EndCompute(in CacheKey key)
        {
            lock (_entries)
            {
                if (_inFlight.Remove(key))
                    System.Threading.Monitor.PulseAll(_entries);
            }
        }

        public void Store(in CacheKey key, float[] mask, PixelRect maskRect, PixelRect outRect)
        {
            lock (_entries)
            {
                // 同一个阴影的旧结果（输出区较小，例如上次只重画了一部分）被新结果取代
                for (int i = _entries.Count - 1; i >= 0; i--)
                    if (_entries[i].Key.Equals(key)) Evict(i);
                if (mask.Length <= _maxFloats)
                {
                    while (_entries.Count > 0 && (_floats + mask.Length > _maxFloats || _entries.Count >= MaxCacheEntries))
                    {
                        int oldest = 0;
                        for (int i = 1; i < _entries.Count; i++)
                            if (_entries[i].LastUsed < _entries[oldest].LastUsed) oldest = i;
                        Evict(oldest);
                    }
                    _entries.Add(new Entry { Key = key, Mask = mask, MaskRect = maskRect, OutRect = outRect, LastUsed = ++_clock });
                    _floats += mask.Length;
                }
                if (_inFlight.Remove(key))
                    System.Threading.Monitor.PulseAll(_entries);
            }
        }

        public void Clear()
        {
            lock (_entries)
            {
                _entries.Clear();
                _floats = 0;
            }
        }

        void Evict(int index)
        {
            _floats -= _entries[index].Mask.Length;
            _entries.RemoveAt(index);
        }
    }

    readonly MaskCache _cache;

    /// <summary>缓存命中次数（本实例；测试与诊断）。</summary>
    internal long CacheHits { get; private set; }

    /// <summary>当前缓存的蒙版总量（浮点数个数；测试与诊断）。</summary>
    internal int CachedFloats => _cache.CachedFloats;

    /// <summary>本实例使用的蒙版缓存（并行光栅的工作上下文共享它）。</summary>
    internal MaskCache Cache => _cache;

    bool TryGetOrBeginCached(in CacheKey key, PixelRect outRect, out float[] mask, out PixelRect maskRect)
    {
        if (!_cache.TryGetOrBegin(key, outRect, out mask, out maskRect)) return false;
        CacheHits++;
        return true;
    }

    void Store(in CacheKey key, float[] mask, PixelRect maskRect, PixelRect outRect) => _cache.Store(key, mask, maskRect, outRect);

    /// <summary>把形状覆盖率的补（1 − 覆盖率）逐行乘进蒙版。</summary>
    sealed class ComplementSink : CoverageSink
    {
        float[] _mask = Array.Empty<float>();
        PixelRect _rect;

        public ComplementSink Reset(float[] mask, PixelRect rect)
        {
            _mask = mask; _rect = rect;
            return this;
        }

        public override void Row(int y, int x, Span<float> coverage) =>
            Kernels.MultiplyByComplement(_mask.AsSpan((y - _rect.Y) * _rect.Width + (x - _rect.X), coverage.Length), coverage);
    }

    readonly ComplementSink _complement = new();

    static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    /// <summary>参数是否都是有限值（否则阴影被忽略，调用方上报降级）。</summary>
    public static bool HasFiniteParameters(in BoxShadowCmd c) =>
        IsFinite(c.OffsetX) && IsFinite(c.OffsetY) && IsFinite(c.Blur) && IsFinite(c.Spread);

    /// <summary>设备像素中的高斯 σ（CSS 的模糊半径为 2σ），钳制到 [0, <see cref="MaxShadowSigma"/>]。</summary>
    public static float Sigma(in BoxShadowCmd c, in Matrix3x2 ctm) => Sigma(c, ctm, out _);

    /// <param name="clamped">σ 超过 <see cref="MaxShadowSigma"/> 被钳制（调用方上报降级）。</param>
    public static float Sigma(in BoxShadowCmd c, in Matrix3x2 ctm, out bool clamped)
    {
        float sigma = c.Blur * 0.5f * ctm.AverageScale();
        if (!(sigma >= 0)) sigma = 0;
        clamped = sigma > MaxShadowSigma;
        return MathF.Min(sigma, MaxShadowSigma);
    }

    /// <summary>σ 被钳制时上报的降级信息。</summary>
    public static string SigmaClampedMessage => $"Box shadow blur limited to sigma {MaxShadowSigma} device px.";

    /// <summary>
    /// 计算阴影的最终覆盖率（未乘颜色）。<paramref name="mask"/> 覆盖 <paramref name="maskRect"/>，需要绘制的部分是其中的
    /// <paramref name="outRect"/>（已与 <paramref name="clipBounds"/> 求交）。不可见时返回 false。
    /// <para>
    /// 与裁剪无关：<paramref name="window"/>（软件后端为整个根目标）之内，<paramref name="outRect"/> 中每个像素的值只取决于形状与 σ，
    /// 不取决于 <paramref name="clipBounds"/>。为此：工作区按降采样倍数 k 对齐到绝对设备坐标的网格；外扩量覆盖模糊的全部支撑
    /// （<see cref="Blur.Support"/>，含块平均与双线性放大）；盒式模糊用定点整数求滑动和（与起点无关）；放大时由绝对坐标求插值位置；
    /// 形状覆盖率按扩大后的窗口光栅化；是否走低分辨率路径及其倍数按整个阴影（与窗口求交）而不是裁剪后的工作区决定。
    /// </para>
    /// </summary>
    /// <summary>阴影蒙版结果；九宫格模式（<see cref="IsNineSlice"/>）把大圆角矩形中间的平直拉伸带折叠，只缓存小尺寸四角与边带。</summary>
    internal readonly struct ShadowPatch
    {
        public readonly float[] Mask;
        public readonly PixelRect MaskRect;
        public readonly PixelRect OutRect;
        public readonly int StretchX0;
        public readonly int ShrinkX;
        public readonly int StretchY0;
        public readonly int ShrinkY;

        public ShadowPatch(float[] mask, PixelRect maskRect, PixelRect outRect,
            int stretchX0 = 0, int shrinkX = 0, int stretchY0 = 0, int shrinkY = 0)
        {
            Mask = mask;
            MaskRect = maskRect;
            OutRect = outRect;
            StretchX0 = stretchX0;
            ShrinkX = shrinkX;
            StretchY0 = stretchY0;
            ShrinkY = shrinkY;
        }

        public bool IsNineSlice => ShrinkX > 0 || ShrinkY > 0;
    }

    /// <summary>
    /// 计算阴影蒙版（供软件合成使用）：大尺寸轴对齐外阴影优先走九宫格（<see cref="TryNineSlice"/>），
    /// 折叠中间平直拉伸区使耗时与缓存占用与卡片宽高解耦，且不同尺寸卡片与窗口缩放帧共用同一份小蒙版。
    /// </summary>
    public bool ComputePatch(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect clipBounds, PixelRect window, out ShadowPatch patch,
        Action<string>? degraded = null)
    {
        if (TryNineSlice(c, ctm, clipBounds, window, out patch, degraded, out bool handled, out _)) return true;
        if (handled) return false;
        if (!Compute(c, ctm, clipBounds, window, out var mask, out var maskRect, out var outRect, degraded))
        {
            patch = default;
            return false;
        }
        patch = new ShadowPatch(mask, maskRect, outRect);
        return true;
    }

    /// <summary>
    /// GPU 图集九宫格阴影入口：优先走 <see cref="TryNineSlice"/> 折叠，未折叠时仅在阴影尺寸不超过图集上限
    /// （<paramref name="maxMaskDim"/> / <paramref name="maxMaskPixels"/>）的前提下才在 CPU 上光栅化，
    /// 避免大卡片先在 CPU 分配数十 MB 浮点蒙版再被 GPU 丢弃回退解析着色器。
    /// </summary>
    public bool TryComputeAtlasPatch(
        in BoxShadowCmd c,
        in Matrix3x2 ctm,
        PixelRect clipBounds,
        PixelRect window,
        int maxMaskDim,
        long maxMaskPixels,
        out ShadowPatch patch,
        out bool invisible,
        Action<string>? degraded = null)
    {
        invisible = false;
        if (TryNineSlice(c, ctm, clipBounds, window, out patch, degraded, out bool handled, out bool exceededLimit, maxMaskDim, maxMaskPixels))
        {
            var mr = patch.MaskRect;
            if (mr.Width > 0 && mr.Height > 0 && mr.Width <= maxMaskDim && mr.Height <= maxMaskDim
                && (long)mr.Width * mr.Height <= maxMaskPixels)
            {
                return true;
            }
            patch = default;
            return false;
        }
        if (exceededLimit)
        {
            patch = default;
            return false;
        }
        if (handled)
        {
            invisible = true;
            patch = default;
            return false;
        }

        // 未走九宫格时，先按阴影包围盒预判是否超出图集上限，超出直接交回 GPU 解析阴影着色器，避免无谓的 CPU 大蒙版分配
        if (clipBounds.IsEmpty || !HasFiniteParameters(c))
        {
            invisible = true;
            patch = default;
            return false;
        }
        float sigma = Sigma(c, ctm, out _);
        int margin = (int)MathF.Ceiling(sigma * 3) + 1;
        var offsetShape = new RoundRect(c.Shape.Rect.Offset(c.OffsetX, c.OffsetY),
            c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var blurred = c.Spread != 0 ? offsetShape.Inflate(c.Spread) : offsetShape;
        if (!(blurred.Rect.Width > 0 && blurred.Rect.Height > 0))
        {
            invisible = true;
            patch = default;
            return false;
        }
        var extent = Inflate(PixelRect.RoundOut(blurred.Rect.TransformBounds(ctm)), margin + 1);
        var vis = extent.Intersect(clipBounds);
        if (vis.IsEmpty)
        {
            invisible = true;
            patch = default;
            return false;
        }
        if (vis.Width > maxMaskDim || vis.Height > maxMaskDim || (long)vis.Width * vis.Height > maxMaskPixels)
        {
            patch = default;
            return false;
        }

        if (!Compute(c, ctm, clipBounds, window, out var mask, out var maskRect, out var outRect, degraded))
        {
            invisible = true;
            patch = default;
            return false;
        }
        if (maskRect.Width <= 0 || maskRect.Height <= 0 || maskRect.Width > maxMaskDim || maskRect.Height > maxMaskDim
            || (long)maskRect.Width * maskRect.Height > maxMaskPixels)
        {
            patch = default;
            return false;
        }
        patch = new ShadowPatch(mask, maskRect, outRect);
        return true;
    }

    public bool Compute(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect clipBounds, PixelRect window, out float[] mask, out PixelRect maskRect,
        out PixelRect outRect, Action<string>? degraded = null)
    {
        // 列表里的卡片阴影形状相同、只是位置不同：先尝试在规范位置上计算并按整数偏移复用（见 TryCanonical），
        // 不必为此先在原位置构造路径
        if (TryCanonical(c, ctm, clipBounds, window, out mask, out maskRect, out outRect, degraded, out bool handled)) return true;
        if (handled) return false;
        return ComputeCore(c, ctm, clipBounds, window, out mask, out maskRect, out outRect, degraded, canonical: false);
    }

    /// <summary>
    /// 外阴影九宫格路径：正缩放平移且完整位于窗口内时，把圆角与模糊支撑之外的平直中段沿 X / Y 折叠掉整数个降采样步长 <c>k</c>，
    /// 在规范位置只光栅化并模糊缩小后的小圆角矩形；合成时中段按单列 / 单行重复展开（中心已挖空为 0 的卡片内部 O(1) 跳过）。
    /// 折叠量只取决于阴影几何与 σ，与 <paramref name="clipBounds"/> 无关，因此保持裁剪无关性。
    /// </summary>
    bool TryNineSlice(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect clipBounds, PixelRect window, out ShadowPatch patch,
        Action<string>? degraded, out bool handled, out bool exceededLimit,
        int maxMaskDim = int.MaxValue, long maxMaskPixels = long.MaxValue)
    {
        patch = default;
        handled = false;
        exceededLimit = false;
        if (clipBounds.IsEmpty || c.Inset != 0 || WorkPixelsOverride is not null || !HasFiniteParameters(c)) return false;
        if (ctm.M12 != 0 || ctm.M21 != 0 || !(ctm.M11 > 0) || !(ctm.M22 > 0)) return false;
        var shape = c.Shape.Rect;
        if (!(shape.Width > 0 && shape.Height > 0)) return false;
        var offsetShape = new RoundRect(shape.Offset(c.OffsetX, c.OffsetY),
            c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var blurred = c.Spread != 0 ? offsetShape.Inflate(c.Spread) : offsetShape;
        if (!(blurred.Rect.Width > 0 && blurred.Rect.Height > 0)) return false;

        float sigma = Sigma(c, ctm, out bool clamped);
        int margin = (int)MathF.Ceiling(sigma * 3) + 1;
        var boxRect = shape.TransformBounds(ctm);
        var blurRect = blurred.Rect.TransformBounds(ctm);
        var approx = Inflate(PixelRect.RoundOut(blurRect), margin + 1);
        if (approx.Intersect(clipBounds).IsEmpty)
        {
            handled = true;
            return false;
        }
        // 卡片滚动部分越出视口边界或宽/高极大时仍可安全折叠为小规范蒙版，只需先排除溢出级病态坐标，并在折叠后检查小蒙版面积上限
        if (approx.Width <= 0 || approx.Height <= 0 || approx.Width > (1 << 24) || approx.Height > (1 << 24)
            || MathF.Abs(ctm.M31) >= 1e6f || MathF.Abs(ctm.M32) >= 1e6f)
            return false;

        int k = Blur.DownsampleFactor(sigma);
        int workMargin = Math.Max(margin, Blur.Support(sigma, k)) + k;
        float leftR = MathF.Max(MathF.Max(c.Shape.TopLeft.Width, c.Shape.BottomLeft.Width),
            MathF.Max(blurred.TopLeft.Width, blurred.BottomLeft.Width)) * ctm.M11;
        float rightR = MathF.Max(MathF.Max(c.Shape.TopRight.Width, c.Shape.BottomRight.Width),
            MathF.Max(blurred.TopRight.Width, blurred.BottomRight.Width)) * ctm.M11;
        float topR = MathF.Max(MathF.Max(c.Shape.TopLeft.Height, c.Shape.TopRight.Height),
            MathF.Max(blurred.TopLeft.Height, blurred.TopRight.Height)) * ctm.M22;
        float botR = MathF.Max(MathF.Max(c.Shape.BottomLeft.Height, c.Shape.BottomRight.Height),
            MathF.Max(blurred.BottomLeft.Height, blurred.BottomRight.Height)) * ctm.M22;

        // 只有在左侧非均匀区（圆角 + 模糊支撑）与右侧非均匀区之间留出足够平直段时才折叠
        int sx0 = (int)MathF.Ceiling(MathF.Max(boxRect.Left + leftR, blurRect.Left + leftR) + workMargin + 2);
        int sx1 = (int)MathF.Floor(MathF.Min(boxRect.Right - rightR, blurRect.Right - rightR) - workMargin - 2);
        int sy0 = (int)MathF.Ceiling(MathF.Max(boxRect.Top + topR, blurRect.Top + topR) + workMargin + 2);
        int sy1 = (int)MathF.Floor(MathF.Min(boxRect.Bottom - botR, blurRect.Bottom - botR) - workMargin - 2);

        int availX = sx1 - sx0 - k;
        int availY = sy1 - sy0 - k;
        // 只要中间留出足够平直段就按整像素折叠：规范尺寸只取决于圆角与 σ（不随原始宽高模 k 漂移），
        // 于是任意宽高的同类卡片及缩放过程都共享同一份小蒙版；两端平直段已留足 workMargin + k，模糊核无交叉。
        int shrinkX = availX > 0 ? availX : 0;
        int shrinkY = availY > 0 ? availY : 0;
        if (shrinkX < 16 && shrinkY < 16) return false;

        double smallPxW = shape.Width * (double)ctm.M11 - shrinkX;
        double smallPxH = shape.Height * (double)ctm.M22 - shrinkY;
        float smallW = (float)(smallPxW / ctm.M11);
        float smallH = (float)(smallPxH / ctm.M22);
        if (!(smallW > 1 && smallH > 1)) return false;

        int tx = approx.X, ty = approx.Y;
        var cc = c;
        cc.Shape = new RoundRect(new Rect(0, 0, smallW, smallH), c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var cm = ctm;
        cm.M31 = ctm.M31 + shape.X * ctm.M11 - tx;
        cm.M32 = ctm.M32 + shape.Y * ctm.M22 - ty;
        int smallApproxW = Math.Max(1, approx.Width - shrinkX);
        int smallApproxH = Math.Max(1, approx.Height - shrinkY);
        if ((long)smallApproxW * smallApproxH > MaxShadowWorkPixels) return false;
        if (maxMaskDim < int.MaxValue || maxMaskPixels < long.MaxValue)
        {
            int minOutW = Math.Max(1, smallApproxW - 2);
            int minOutH = Math.Max(1, smallApproxH - 2);
            int estWorkW = minOutW + 2 * workMargin;
            int estWorkH = minOutH + 2 * workMargin;
            bool willLowRes = LowResShadow(new PixelRect(0, 0, estWorkW, estWorkH), sigma, out _);
            int minMaskW = willLowRes ? minOutW : estWorkW;
            int minMaskH = willLowRes ? minOutH : estWorkH;
            if (minMaskW > maxMaskDim || minMaskH > maxMaskDim || (long)minMaskW * minMaskH > maxMaskPixels)
            {
                exceededLimit = true;
                return false;
            }
        }
        var bound = new PixelRect(-2, -2, smallApproxW + 4, smallApproxH + 4);
        if (!ComputeCore(cc, cm, default, default, out var m, out var mr, out var or, null, canonical: true, bound)) return false;

        var placedMaskRect = new PixelRect(mr.X + tx, mr.Y + ty, mr.Width, mr.Height);
        if (shrinkX > 0 && (sx0 < placedMaskRect.X || sx0 >= placedMaskRect.Right)) return false;
        if (shrinkY > 0 && (sy0 < placedMaskRect.Y || sy0 >= placedMaskRect.Bottom)) return false;

        handled = true;
        if (clamped) degraded?.Invoke(SigmaClampedMessage);
        var placed = new PixelRect(or.X + tx, or.Y + ty, or.Width + shrinkX, or.Height + shrinkY);
        var outRect = placed.Intersect(clipBounds);
        if (outRect.IsEmpty) return false;
        patch = new ShadowPatch(m, placedMaskRect, outRect, sx0, shrinkX, sy0, shrinkY);
        return true;
    }

    /// <param name="canonical">
    /// 规范位置上的计算（见 <see cref="TryCanonical"/>）：形状已平移到局部原点、设备平移只剩阴影范围之内的小数部分；
    /// 窗口与裁剪都取阴影自身的完整范围，结果只取决于缓存键。
    /// </param>
    /// <param name="canonicalBound">规范计算时阴影范围必须落在其中（由调用方的估计给出）；否则放弃，由调用方按原位置计算。</param>
    bool ComputeCore(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect clipBounds, PixelRect window, out float[] mask, out PixelRect maskRect,
        out PixelRect outRect, Action<string>? degraded, bool canonical, PixelRect canonicalBound = default)
    {
        mask = Array.Empty<float>();
        maskRect = outRect = default;
        // 规范计算的裁剪与窗口在求出阴影范围之后才确定（见下方），传入的是占位值
        if ((!canonical && clipBounds.IsEmpty) || !HasFiniteParameters(c)) return false;
        float sigma = Sigma(c, ctm, out bool clamped);
        if (clamped) degraded?.Invoke(SigmaClampedMessage);
        int margin = (int)MathF.Ceiling(sigma * 3) + 1;
        var offsetShape = new RoundRect(c.Shape.Rect.Offset(c.OffsetX, c.OffsetY),
            c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var box = _boxScratch.Clear().AddRoundRect(c.Shape).ToPathShared();

        VectorPath blurred;
        PixelRect extentBase;
        bool inset = c.Inset != 0;
        if (!inset)
        {
            blurred = _blurredScratch.Clear().AddRoundRect(c.Spread != 0 ? offsetShape.Inflate(c.Spread) : offsetShape).ToPathShared();
            extentBase = Inflate(DeviceBounds(blurred, ctm), margin);
        }
        else
        {
            blurred = _blurredScratch.Clear().AddRoundRect(offsetShape.Inflate(-c.Spread)).ToPathShared();
            extentBase = DeviceBounds(box, ctm);
        }
        if (canonical)
        {
            // 浮点精度失效（病态的超大坐标配合极小缩放）时规范位置的范围可能与估计相差很远：不在估计之内就放弃，
            // 否则规范计算不受窗口约束，工作区可能任意大
            if (extentBase.X < canonicalBound.X || extentBase.Y < canonicalBound.Y
                || extentBase.Right > canonicalBound.Right || extentBase.Bottom > canonicalBound.Bottom) return false;
            // 规范计算：窗口与裁剪都取阴影的完整范围（它们只由形状与 σ 决定），整个阴影一次算出、供任意裁剪复用
            window = extentBase;
            clipBounds = extentBase;
        }
        outRect = extentBase.Intersect(clipBounds);
        if (outRect.IsEmpty) return false;

        // 降采样倍数与外扩量只取决于 σ（以及整个阴影的大小），与裁剪无关
        int k = Blur.DownsampleFactor(sigma);
        int workMargin = Math.Max(margin, Blur.Support(sigma, k)) + k;
        var extent = Inflate(extentBase, workMargin).Intersect(Inflate(window, workMargin + k));
        bool lowRes = LowResShadow(extent, sigma, out int kl);
        if (lowRes)
        {
            k = kl;
            workMargin = Math.Max(margin, Blur.Support(sigma, k)) + k;
        }
        // 相同几何的阴影（界面的大多数重绘：文字、悬停状态变了，卡片没动）直接复用上次的结果。
        // 蒙版与裁剪无关，所以裁剪后的输出区只要落在缓存项的输出区之内就可以用。
        var key = new CacheKey(c, ctm, window, WorkPixelsOverride ?? MaxShadowWorkPixels);
        if (TryGetOrBeginCached(key, outRect, out mask, out maskRect)) return true;

        bool stored = false;
        try
        {
            var rasterWindow = Inflate(window, workMargin + k);
            var work = AlignOut(Inflate(outRect, workMargin), k);
            if (lowRes)
            {
                mask = BlurredLowRes(blurred, ctm, work, outRect, sigma, k, inset, rasterWindow);
                maskRect = outRect;
            }
            else
            {
                mask = Coverage(blurred, ctm, work, rasterWindow);
                if (inset)
                    for (int i = 0; i < mask.Length; i++) mask[i] = 1 - mask[i];
                Blur.Gaussian(mask, work.Width, work.Height, sigma, work.X, work.Y);
                maskRect = work;
            }
            if (inset)
            {
                // 内阴影：乘上形状覆盖率，形状之外必须变成 0，需要完整的形状蒙版
                Kernels.Multiply(mask, Coverage(box, ctm, maskRect, rasterWindow, scratch: true));
                if (_shape.Length > MaxRetainedScratch) _shape = Array.Empty<float>();
            }
            else
            {
                // 外阴影：挖掉形状。光栅器没有送来的像素覆盖率为 0，乘 (1 - 0) 不变，
                // 所以逐行直接乘进蒙版即可，不必再分配一份与工作区等大的形状蒙版
                _scratch.Clear();
                Flattener.FlattenToPolygons(box, ctm, Flattener.DefaultTolerance, _scratch, CullRect.FromPixels(rasterWindow, 1));
                _rasterizer.Fill(_scratch, box.FillRule, true, maskRect, rasterWindow, _complement.Reset(mask, maskRect));
            }
            Store(key, mask, maskRect, outRect);
            stored = true;
            return true;
        }
        finally
        {
            if (!stored) _cache.EndCompute(key);
        }
    }

    /// <summary>
    /// 平移无关的复用：变换只有正缩放与平移、阴影完整位于窗口之内（窗口不影响结果）时，把形状平移到局部原点、设备平移量减去
    /// 阴影范围左上角的整数坐标 <c>T</c>，在这个规范位置上计算（结果只取决于缓存键，与位置和渲染顺序无关），
    /// 再按 <c>T</c> 平移回来。同一尺寸的阴影（列表中的卡片）因此共用一份蒙版。
    /// 输出区取规范结果的范围（平移回来）与裁剪的交集。不满足条件时 <paramref name="handled"/> 为 false，调用方按原位置计算。
    /// </summary>
    bool TryCanonical(in BoxShadowCmd c, in Matrix3x2 ctm, PixelRect clipBounds, PixelRect window, out float[] mask, out PixelRect maskRect,
        out PixelRect outRect, Action<string>? degraded, out bool handled)
    {
        mask = Array.Empty<float>();
        maskRect = outRect = default;
        handled = false;
        if (clipBounds.IsEmpty || !HasFiniteParameters(c)) return false;
        if (ctm.M12 != 0 || ctm.M21 != 0 || !(ctm.M11 > 0) || !(ctm.M22 > 0)) return false;
        float sigma = Sigma(c, ctm, out bool clamped);
        int margin = (int)MathF.Ceiling(sigma * 3) + 1;
        // 阴影范围的估计（与 ComputeCore 的 extentBase 相同的构造，但直接由矩形求得、不构造路径）；
        // 只用来判断是否完整位于窗口内与选取平移量，留 1 像素余量，最终范围由规范计算给出
        var shape = c.Shape.Rect;
        PixelRect approx;
        if (c.Inset == 0)
        {
            var blurred = shape.Offset(c.OffsetX, c.OffsetY).Inflate(c.Spread);
            approx = Inflate(PixelRect.RoundOut(blurred.TransformBounds(ctm)), margin + 1);
        }
        else approx = Inflate(PixelRect.RoundOut(shape.TransformBounds(ctm)), 1);
        if (approx.Intersect(clipBounds).IsEmpty)
        {
            handled = true;
            return false;
        }
        bool insideWindow = approx.X >= window.X && approx.Y >= window.Y && approx.Right <= window.Right && approx.Bottom <= window.Bottom;
        if (!insideWindow)
        {
            if (WorkPixelsOverride is not null || approx.Width <= 0 || approx.Height <= 0
                || (long)approx.Width * approx.Height > MaxShadowWorkPixels
                || MathF.Abs(ctm.M31) >= 1e6f || MathF.Abs(ctm.M32) >= 1e6f)
                return false;
        }
        // 平移量取估计范围的左上角：规范结果的降采样网格对齐到阴影自身（而不是绝对坐标），任意整数间距的卡片都能共用。
        // 全量重画与局部重画用的是同一份规范结果，裁剪无关性不受影响
        int tx = approx.X, ty = approx.Y;
        var cc = c;
        cc.Shape = new RoundRect(new Rect(0, 0, shape.Width, shape.Height), c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var cm = ctm;
        cm.M31 = ctm.M31 + shape.X * ctm.M11 - tx;
        cm.M32 = ctm.M32 + shape.Y * ctm.M22 - ty;
        var bound = new PixelRect(-2, -2, approx.Width + 4, approx.Height + 4);
        if (!ComputeCore(cc, cm, default, default, out var m, out var mr, out var or, null, canonical: true, bound)) return false;
        // 规范计算已经得出结论（含「不可见」）：σ 被钳制的降级只上报一次
        handled = true;
        if (clamped) degraded?.Invoke(SigmaClampedMessage);
        var placed = new PixelRect(or.X + tx, or.Y + ty, or.Width, or.Height);
        outRect = placed.Intersect(clipBounds);
        if (outRect.IsEmpty) return false;
        mask = m;
        maskRect = new PixelRect(mr.X + tx, mr.Y + ty, mr.Width, mr.Height);
        return true;
    }

    /// <summary>
    /// 整个阴影（<paramref name="extent"/>，与裁剪无关）超过像素上限且 σ 足够大（可降采样）时走低分辨率路径；<paramref name="k"/> 为降采样倍数。
    /// </summary>
    static bool LowResShadow(PixelRect extent, float sigma, out int k)
    {
        // 与 Blur.Gaussian 的降采样倍数相同（σ/k ≥ 2，至多 8），工作区仍太大时再加大倍数，使低分辨率蒙版不超过上限
        k = Blur.DownsampleFactor(sigma);
        long area = extent.IsEmpty ? 0 : (long)extent.Width * extent.Height;
        long budget = WorkPixelsOverride ?? MaxShadowWorkPixels;
        if (k < 2 || area <= budget) return false;
        if (budget > 0) k = Math.Max(k, (int)Math.Ceiling(Math.Sqrt((double)area / budget)));
        // 模糊后的信号在 σ 的尺度上变化：块平均（宽 k 的盒）加双线性放大（宽 k 的三角）只让等效 σ 变为 √(σ² + k²/4)，
        // k ≤ σ/8 时不到 0.2%。大 σ 时按此加大倍数，低分辨率蒙版只有约 (6·8)² 个像素，耗时与内存只与输出区成正比
        k = Math.Max(k, (int)(sigma / 8));
        return true;
    }

    /// <summary>
    /// 在 1/k 分辨率上直接求形状覆盖率（解析覆盖率即块平均，与先全分辨率再降采样相同）、模糊，再只把 <paramref name="outRect"/>
    /// 部分放大回全分辨率。<paramref name="work"/> 对齐到 k 的倍数，低分辨率像素 i 覆盖绝对设备坐标 [i·k, (i+1)·k)。
    /// 内存约为 (工作区/k)² + 输出区。
    /// </summary>
    float[] BlurredLowRes(VectorPath path, in Matrix3x2 ctm, PixelRect work, PixelRect outRect, float sigma, int k, bool invert, PixelRect window)
    {
        var lowRect = new PixelRect(FloorDiv(work.X, k), FloorDiv(work.Y, k), work.Width / k, work.Height / k);
        int lw = lowRect.Width, lh = lowRect.Height;
        var low = new float[lw * lh];
        var toLow = ctm * Matrix3x2.CreateScale(1f / k);
        var lowWindow = PixelRect.FromLTRB(FloorDiv(window.X, k), FloorDiv(window.Y, k), CeilDiv(window.Right, k), CeilDiv(window.Bottom, k));
        _scratch.Clear();
        Flattener.FlattenToPolygons(path, toLow, Flattener.DefaultTolerance / k, _scratch, CullRect.FromPixels(lowWindow, 1));
        _rasterizer.Fill(_scratch, path.FillRule, true, lowRect, lowWindow, new MaskSink(low, lowRect, null));
        if (invert)
            for (int i = 0; i < low.Length; i++) low[i] = 1 - low[i];
        Blur.BoxBlurLow(low, lw, lh, sigma / k);
        var mask = new float[outRect.Width * outRect.Height];
        Blur.UpsampleInto(low, lw, lh, k, lowRect.X, lowRect.Y, outRect.X, outRect.Y, mask, outRect.Width, outRect.Height);
        return mask;
    }

    static PixelRect DeviceBounds(VectorPath path, in Matrix3x2 ctm) => PixelRect.RoundOut(path.Bounds.TransformBounds(ctm));

    static PixelRect Inflate(PixelRect r, int d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    /// <summary>向外对齐到 k 的倍数（绝对设备坐标）。</summary>
    static PixelRect AlignOut(PixelRect r, int k) =>
        k <= 1 ? r : PixelRect.FromLTRB(FloorDiv(r.X, k) * k, FloorDiv(r.Y, k) * k, CeilDiv(r.Right, k) * k, CeilDiv(r.Bottom, k) * k);

    internal static int FloorDiv(int a, int b) => a >= 0 ? a / b : -(int)(((long)-a + b - 1) / b);
    static int CeilDiv(int a, int b) => -FloorDiv(-a, b);

    // 形状自身的覆盖率只用来与模糊结果相乘，用完即弃：复用同一块缓冲，避免每个阴影多分配一份与工作区等大的数组。
    // 超过上限（约 1 MB）的缓冲不保留，免得一次大阴影让进程长期多占内存。
    float[] _shape = Array.Empty<float>();
    const int MaxRetainedScratch = 1 << 18;

    /// <summary>
    /// 路径在 <paramref name="rect"/> 内的覆盖率。<paramref name="scratch"/> 为 true 时返回复用的缓冲
    /// （长度可能大于 <c>rect</c> 的像素数，只有前面的部分有效，下次调用前有效）。
    /// </summary>
    float[] Coverage(VectorPath path, in Matrix3x2 ctm, PixelRect rect, PixelRect window, bool scratch = false)
    {
        int n = rect.Width * rect.Height;
        float[] mask;
        if (!scratch) mask = new float[n];
        else if (_shape.Length < n) mask = _shape = new float[n];
        else
        {
            mask = _shape;
            Array.Clear(mask, 0, n);
        }
        _scratch.Clear();
        Flattener.FlattenToPolygons(path, ctm, Flattener.DefaultTolerance, _scratch, CullRect.FromPixels(window, 1));
        _rasterizer.Fill(_scratch, path.FillRule, true, rect, window, new MaskSink(mask, rect, null));
        return mask;
    }
}
