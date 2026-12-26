using System;
using System.Diagnostics;
using AwAUI.Graphics;
using AwAUI.Render.Compositing;
using AwAUI.Render.Raster;
using AwAUI.Scene;

namespace AwAUI.Render;

/// <summary>
/// 纯 C# 软件渲染后端：CPU 光栅化，输出到平台帧缓冲或离屏位图。
/// 没有 GPU、驱动被列入黑名单或在 Headless 测试中都可以使用。
/// </summary>
public sealed class SoftwareRenderBackend : RenderBackend
{
    public override string Name => "Software";

    public override BackendCapabilities Capabilities =>
        BackendCapabilities.RetainedLayers | BackendCapabilities.BlurFilter | BackendCapabilities.BackdropFilter |
        BackendCapabilities.ColorGlyphs | BackendCapabilities.AdvancedBlendModes | BackendCapabilities.SubpixelText;

    public override RenderTarget CreateRenderTarget(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        var fb = surface.GetFeature<IFramebufferSurface>()
                 ?? throw new NotSupportedException("The software backend requires a surface with IFramebufferSurface.");
        return new FramebufferRenderTarget(this, surface, fb);
    }

    public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale) => new BitmapRenderTarget(this, size, scale);

    RenderCacheOptions? _cacheOptions;

    /// <summary>
    /// 默认使用可用的原生字形微调；跨平台逐像素比对时可关闭，统一使用轮廓光栅化。
    /// <see cref="RenderCacheOptions.UseNativeGlyphRasterization"/>（说明了哪些文字总是走轮廓光栅化）设置时优先于此项。
    /// </summary>
    public bool UseNativeGlyphRasterization { get; init; } = true;

    internal RasterContext CreateContext()
    {
        var context = new RasterContext(ReportDegradation)
        {
            UseNativeGlyphRasterization = _cacheOptions?.UseNativeGlyphRasterization ?? UseNativeGlyphRasterization,
        };
        if (_cacheOptions is not null) context.ApplyCacheOptions(_cacheOptions);
        return context;
    }

    /// <inheritdoc />
    public override void ConfigureCacheOptions(RenderCacheOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        _cacheOptions = options.Clone();
        if (options.RasterThreads is int threads && threads >= 0)
            RasterThreads = threads;
    }

    /// <inheritdoc />
    public override RenderCacheMetrics? GetCacheMetrics() => new RenderCacheMetrics
    {
        TotalTextureBytes = null,
        ImageCacheBytes = 0,
        ImageCacheBudgetBytes = _cacheOptions?.MaxRasterImageCacheBytes is long img && img > 0 ? img : RasterContext.ImageCacheBudget,
        RetainedLayerBytes = 0,
        RetainedLayerBudgetBytes = 0,
        GlyphCacheBytes = 0,
        GlyphCacheBudgetBytes = _cacheOptions?.MaxGlyphCacheBytes is long glyph && glyph > 0 ? glyph : GlyphCache.DefaultMaxBytes,
    };

    int _rasterThreads;

    /// <summary>
    /// 大面积重画（整帧、窗口缩放、大块损伤）时并行光栅的最大线程数（含渲染线程）。0（默认）为自动：处理器数，至多 4；1 为串行。
    /// 大区域按行或列并行重放；小区域串行。自动模式共享至多三个按需启动的辅助线程，空闲后退出。
    /// 显式指定更高的线程数时，超过自动上限的辅助任务由运行时线程池处理。
    /// </summary>
    public int RasterThreads
    {
        get => _rasterThreads;
        set => _rasterThreads = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>自动模式的线程数上限：再多时每个条带重放命令流的固定开销抵消并行的收益，还要多占工作线程。</summary>
    internal const int MaxAutoRasterThreads = 4;

    internal int EffectiveRasterThreads =>
        s_singleThreaded ? 1 : _rasterThreads > 0 ? _rasterThreads : Math.Min(Environment.ProcessorCount, MaxAutoRasterThreads);

    /// <summary>浏览器（WebAssembly）运行时：主线程不能阻塞等待工作线程，总是串行光栅。</summary>
    static readonly bool s_singleThreaded =
        System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Create("BROWSER"));
}

/// <summary>软件后端一帧的工作量统计（确定性，可用于测量滚动快路径的效果）。</summary>
public readonly struct SoftwareFrameStats
{
    public SoftwareFrameStats(long rasterizedPixels, long rasterWork, long commandCount, int blitCalls, long blitPixels)
    {
        RasterizedPixels = rasterizedPixels;
        RasterWork = rasterWork;
        CommandCount = commandCount;
        BlitCalls = blitCalls;
        BlitPixels = blitPixels;
    }

    /// <summary>实际着色的像素数（已按损伤区域裁剪；帧间位块搬移不计入）。</summary>
    public long RasterizedPixels { get; }

    /// <summary>光栅器与填充的抽象工作量（与 <see cref="RasterContext.MaxWorkPerFrame"/> 同单位）。</summary>
    public long RasterWork { get; }

    /// <summary>重放的 DisplayList 命令数（含嵌套列表展开）。</summary>
    public long CommandCount { get; }

    /// <summary>帧间位块搬移的次数（纯滚动快路径为 1，其余为 0）。</summary>
    public int BlitCalls { get; }

    /// <summary>帧间位块搬移复制的像素数。</summary>
    public long BlitPixels { get; }
}

/// <summary>渲染到自有位图的离屏目标。</summary>
public sealed class BitmapRenderTarget : RenderTarget
{
    readonly SoftwareRenderBackend _backend;
    readonly RasterContext _context;
    Bitmap _bitmap;
    double _scale;
    SoftwareCompositor? _compositor;
    SoftwareSceneTarget? _sceneTarget;

    internal BitmapRenderTarget(SoftwareRenderBackend backend, PixelSize size, double scale)
    {
        _backend = backend;
        _context = backend.CreateContext();
        _bitmap = new Bitmap(size);
        _scale = scale;
    }

    public Bitmap Bitmap => _bitmap;
    public override PixelSize PixelSize => _bitmap.Size;
    public override double Scale => _scale;

    /// <summary>最近一次 <see cref="Render"/> 的工作量统计。</summary>
    public SoftwareFrameStats LastFrameStats => new(_context.LastFrameRasterizedPixels, _context.LastFrameWork,
        _context.LastFrameCommands, _context.LastFrameBlitCalls, _context.LastFrameBlitPixels);

    /// <summary>最近一次 <see cref="Render"/> 使用的条带数（1 为串行；测试与诊断用）。</summary>
    internal int LastFrameBands => _context.LastFrameBands;

    /// <summary>最近一次 <see cref="SceneRenderTarget.RenderScene"/> 的合成统计。</summary>
    public CompositorFrameStats? LastCompositorStats { get; private set; }

    public override T? GetFeature<T>() where T : class =>
        typeof(T) == typeof(SceneRenderTarget) ? (_sceneTarget ??= new SoftwareSceneTarget(RenderScene)) as T : base.GetFeature<T>();

    public override void Resize(PixelSize size, double scale)
    {
        _context.InvalidateRetainedFrame();
        _scale = scale;
        if (size == _bitmap.Size) return;
        _bitmap.Dispose();
        _bitmap = new Bitmap(size);
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        _context.MaxThreads = _backend.EffectiveRasterThreads;
        _context.AutoSchedule = _backend.RasterThreads == 0;
        _context.Render(content, _bitmap, _scale, options, retainFrame: true);
    }

    void RenderScene(SceneFrame frame, in RenderOptions options)
    {
        _context.InvalidateRetainedFrame();
        LastCompositorStats = (_compositor ??= new SoftwareCompositor()).Composite(frame, _bitmap, options);
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format) =>
        PixelCopy.Copy(_bitmap, rect, destination, format);

    public override void Dispose()
    {
        _compositor?.Dispose();
        _compositor = null;
        _bitmap.Dispose();
        _context.ReleasePooledResources();
    }
}

/// <summary>渲染到平台帧缓冲（锁定 → 绘制 → 提交）。</summary>
internal sealed class FramebufferRenderTarget : RenderTarget
{
    readonly SoftwareRenderBackend _backend;
    readonly RasterContext _context;
    readonly NativeSurface _surface;
    readonly IFramebufferSurface _framebuffer;
    readonly ISoftwareLcdTextSurface? _lcdSurface;
    readonly ISoftwareRasterTimingSink? _timing;
    LcdPixelGeometry _lastLcdGeometry;
    SoftwareCompositor? _compositor;
    SoftwareSceneTarget? _sceneTarget;

    public FramebufferRenderTarget(SoftwareRenderBackend backend, NativeSurface surface, IFramebufferSurface framebuffer)
    {
        _backend = backend;
        _context = backend.CreateContext();
        _surface = surface;
        _framebuffer = framebuffer;
        _lcdSurface = surface.GetFeature<ISoftwareLcdTextSurface>();
        _timing = surface.GetFeature<ISoftwareRasterTimingSink>();
    }

    // 宿主经 Resize 请求的缩放相对表面 DPI 的倍数（UIHost.ContentScale；默认 1）。表面 DPI 变化时仍跟随表面。
    double _scaleMultiplier = 1;

    public override PixelSize PixelSize => _surface.Size;
    public override double Scale => _surface.Scale * _scaleMultiplier;

    public override T? GetFeature<T>() where T : class =>
        typeof(T) == typeof(SceneRenderTarget) ? (_sceneTarget ??= new SoftwareSceneTarget(RenderScene)) as T : base.GetFeature<T>();

    /// <summary>尺寸始终跟随表面；<paramref name="scale"/> 与表面 DPI 不同时（内容缩放）记下二者之比。</summary>
    public override void Resize(PixelSize size, double scale)
    {
        double surfaceScale = _surface.Scale;
        double multiplier = scale > 0 && !double.IsInfinity(scale) && surfaceScale > 0 ? scale / surfaceScale : 1;
        _scaleMultiplier = Math.Abs(multiplier - 1) < 1e-9 ? 1 : multiplier;
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        // 背景滤镜会重新采样已经绘制的像素；这种帧始终保持灰度。
        var geometry = !content.HasBackdrop && options.ClearColor.IsOpaque
            ? _lcdSurface?.LcdPixelGeometry ?? LcdPixelGeometry.Unknown : LcdPixelGeometry.Unknown;
        var effectiveOptions = GeometryChangedOptions(options, geometry);
        long lockStart = _timing is null ? 0 : Stopwatch.GetTimestamp();
        using var locked = LockForRender(effectiveOptions);
        long lockTicks = _timing is null ? 0 : Stopwatch.GetTimestamp() - lockStart;
        var bitmap = Bitmap.Wrap(locked.Address, locked.Size, locked.RowBytes, locked.Format);
        _context.MaxThreads = _backend.EffectiveRasterThreads;
        _context.AutoSchedule = _backend.RasterThreads == 0;
        long start = _timing is null ? 0 : Stopwatch.GetTimestamp();
        _context.Render(content, bitmap, Scale, effectiveOptions, geometry, measureRasterArea: _timing is not null);
        if (_timing is { } timing)
            timing.RecordSoftwareRasterTiming(new SoftwareRasterTiming(lockTicks, Stopwatch.GetTimestamp() - start,
                _context.LastFrameRasterAreaPixels, _context.LastFrameBlitPixels));
        _lastLcdGeometry = geometry;
    }

    void RenderScene(SceneFrame frame, in RenderOptions options)
    {
        var effectiveOptions = GeometryChangedOptions(options, LcdPixelGeometry.Unknown);
        long lockStart = _timing is null ? 0 : Stopwatch.GetTimestamp();
        using var locked = _framebuffer.LockForUpdate(effectiveOptions.Damage);
        long lockTicks = _timing is null ? 0 : Stopwatch.GetTimestamp() - lockStart;
        var bitmap = Bitmap.Wrap(locked.Address, locked.Size, locked.RowBytes, locked.Format);
        var compositor = _compositor ??= new SoftwareCompositor();
        long start = _timing is null ? 0 : Stopwatch.GetTimestamp();
        compositor.Composite(frame, bitmap, effectiveOptions);
        if (_timing is { } timing)
        {
            long rasterTicks = Stopwatch.GetTimestamp() - start;
            var full = new PixelRect(0, 0, bitmap.Width, bitmap.Height);
            var area = effectiveOptions.Damage is { } damage ? full.Intersect(damage) : full;
            timing.RecordSoftwareRasterTiming(new SoftwareRasterTiming(lockTicks, rasterTicks, (long)area.Width * area.Height, 0));
        }
        _lastLcdGeometry = LcdPixelGeometry.Unknown;
    }

    ILockedFramebuffer LockForRender(in RenderOptions options)
    {
        if (options.Damage is not { } damage)
            return options.DamageRects is { Count: > 0 } ? _framebuffer.Lock() : _framebuffer.LockForUpdate(null);

        if (options.Shift is { IsEmpty: false } shift)
        {
            // 与 FramebufferBlit 一致，先裁剪源区，再裁剪平移后的目标，最后才计算包围盒。
            var size = PixelSize;
            var full = new PixelRect(0, 0, size.Width, size.Height);
            var source = shift.Source.Intersect(full);
            var dest = new PixelRect(source.X + shift.Dx, source.Y + shift.Dy, source.Width, source.Height);
            damage = damage.Intersect(full).Union(dest.Intersect(full));
        }
        return _framebuffer.LockForUpdate(damage);
    }

    RenderOptions GeometryChangedOptions(in RenderOptions options, LcdPixelGeometry geometry) =>
        geometry == _lastLcdGeometry ? options : new RenderOptions(options.ClearColor, visualSlots: options.VisualSlots);

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        using var locked = _framebuffer.LockForUpdate(default(PixelRect));
        var bitmap = Bitmap.Wrap(locked.Address, locked.Size, locked.RowBytes, locked.Format);
        PixelCopy.Copy(bitmap, rect, destination, format);
    }

    public override void Dispose()
    {
        _compositor?.Dispose();
        _compositor = null;
        _context.ReleasePooledResources();
    }
}

internal delegate void SceneRenderAction(SceneFrame frame, in RenderOptions options);

internal sealed class SoftwareSceneTarget : SceneRenderTarget
{
    readonly SceneRenderAction _render;
    public SoftwareSceneTarget(SceneRenderAction render) => _render = render;
    public override void RenderScene(SceneFrame frame, in RenderOptions options) => _render(frame, options);
}

internal static class PixelCopy
{
    public static void Copy(Bitmap source, PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        rect = rect.Intersect(new PixelRect(0, 0, source.Width, source.Height));
        int o = 0;
        bool swap = format != source.Format;
        for (int y = rect.Y; y < rect.Bottom; y++)
        {
            var row = source.GetRow(y).Slice(rect.X * 4, rect.Width * 4);
            if (!swap) row.CopyTo(destination.Slice(o));
            else
                for (int i = 0; i < row.Length; i += 4)
                {
                    destination[o + i] = row[i + 2]; destination[o + i + 1] = row[i + 1];
                    destination[o + i + 2] = row[i]; destination[o + i + 3] = row[i + 3];
                }
            o += row.Length;
        }
    }
}
