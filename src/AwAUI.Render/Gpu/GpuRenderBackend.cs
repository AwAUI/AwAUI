using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Gpu.Frame;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;
using AwAUI.Scene;

namespace AwAUI.Render.Gpu;

/// <summary>
/// GPU 渲染后端（design/03「GPU 渲染管线」）：在任意 <see cref="GpuDevice"/> 上实现 <see cref="RenderBackend"/>。
/// 矩形、圆角矩形、矩形描边与盒阴影在片元着色器里解析求覆盖率；路径、字形与裁剪蒙版在 CPU 上用与软件后端相同的光栅器生成 A8 掩码，
/// 放进共享图集；渐变经查找表纹理；图层渲染到离屏纹理后合成；读目标的混合模式先拷贝目标区域。输出与软件后端在容差内一致。
/// <para>
/// 线程模型：后端及其全部渲染目标只在一个线程上使用（渲染线程）。图集、字形缓存、路径掩码缓存与纹理池在渲染目标之间共享。
/// 位图（DrawImage）上传为纹理，按（位图，内容版本）缓存，缩小用 CPU 构造的 mip 级别，与软件后端采样相同的纹素。
/// 支持保留层（<see cref="BackendCapabilities.RetainedLayers"/>）：按 <see cref="LayerId"/> / 内容版本缓存离屏层纹理并按树序合成。
/// 滤镜与背景滤镜经离屏纹理的多 pass 计划执行；COLR v0 分层字形与 sbix / CBDT 位图字形按各自颜色或位图绘制。
/// </para>
/// </summary>
public sealed class GpuRenderBackend : RenderBackend
{
    static readonly double StopwatchTickToTimeSpanTick = (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;

    readonly GpuDevice _device;
    readonly bool _ownsDevice;
    readonly MaskAtlas _atlas;
    MaskAtlas? _lcdAtlas;
    readonly GradientLuts _luts;
    readonly GlyphCache _glyphs = new();
    readonly PathMaskCache _paths = new();
    /// <summary>
    /// 离屏纹理空闲多少帧后释放。背景模糊只在背后内容变化时才执行，两次之间常隔数百帧；太早释放会让每次切换页面都重建整条模糊链的纹理。
    /// 驻留量另由 <see cref="TexturePool.MaxIdleBytes"/> 限制。
    /// </summary>
    const int PooledTextureIdleFrames = 600;

    readonly TexturePool _pool;
    readonly ImageTextures _images;
    readonly GpuLayerCache _layerCache = new();
    readonly RetainedTargetCache _backdrops = new(maxEntries: 8, budgetBytes: 16L << 20);
    readonly RetainedTargetCache _largeShadows = new(maxEntries: 16, budgetBytes: 16L << 20);
    // 已编码、尚未确认提交：命令被丢弃时保留纹理没有写入，下一帧开始前作废
    bool _retainedUnsubmitted;
    readonly Dictionary<LayerId, GpuLayerCache.Entry> _resolvedLayers = new();
    readonly FrameGraph _graph = new();
    readonly FrameRecorder _recorder;
    readonly FrameEncoder _encoder;
    readonly List<GpuSurfaceFrame> _pendingConsumedFrames = new();
    BackendGpuInteropFeature? _interopFeature;
    int _deviceGeneration;
    long _frame;
    long _retainSince = long.MaxValue;
    long _lastAtlasEvictions;
    long _lastLcdAtlasEvictions;
    long _retainedLayerHits;
    long _retainedLayerMisses;
    bool _disposed;

    /// <param name="device">GPU 设备。</param>
    /// <param name="ownsDevice">为 true 时后端释放时一并释放设备。</param>
    public GpuRenderBackend(GpuDevice device, bool ownsDevice = true)
        : this(device, ownsDevice, DefaultAtlasPageSize(device), MaskAtlas.DefaultMaxPages) { }

    static int DefaultAtlasPageSize(GpuDevice device) => MaskAtlas.DefaultPageSize;

    /// <summary>测试用：指定图集页的大小与页数上限（小图集用来检验淘汰与跨页）。</summary>
    internal GpuRenderBackend(GpuDevice device, bool ownsDevice, int atlasPageSize, int atlasMaxPages)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _ownsDevice = ownsDevice;
        _atlas = new MaskAtlas(device, atlasPageSize, atlasMaxPages);
        _luts = new GradientLuts(device);
        _pool = new TexturePool(device);
        _images = new ImageTextures(device);
        _recorder = new FrameRecorder(_atlas, _luts, _glyphs, _paths, ReportDegradation, device.Capabilities)
        {
            Images = _images,
            Backend = this,
            GetLcdAtlas = EnsureLcdAtlas,
            RetainedBackdrops = _backdrops,
            RetainedShadows = _largeShadows,
        };
        _encoder = new FrameEncoder(device, _pool, ReportDegradation);
        device.DeviceLost += OnDeviceLost;
    }

    /// <summary>
    /// 默认使用可用的原生字形微调；跨平台逐像素比对时可关闭，统一使用轮廓光栅化（与 <see cref="SoftwareRenderBackend.UseNativeGlyphRasterization"/> 相同）。
    /// 由工厂方法创建的后端用 <see cref="RenderCacheOptions.UseNativeGlyphRasterization"/> 设置。
    /// </summary>
    public bool UseNativeGlyphRasterization
    {
        get => _recorder.UseNativeGlyphRasterization;
        init => _recorder.UseNativeGlyphRasterization = value;
    }

    internal bool IsDisposed => _disposed;
    internal int DeviceGeneration => Volatile.Read(ref _deviceGeneration);
    /// <summary>最近一帧的帧号（渲染一次递增一次）。</summary>
    internal long FrameNumber => _frame;

    /// <summary>窗口画面的常驻副本应当释放：设备资源作废，或显式的激进内存回收。</summary>
    internal event Action? SurfaceCopiesReleased;

    internal bool IsCurrentGeneration(int generation) => !_disposed && Volatile.Read(ref _deviceGeneration) == generation;

    public override T? GetFeature<T>() where T : class
    {
        if (typeof(T) == typeof(GpuInteropFeature))
        {
            if (_disposed) return null;
            if (_interopFeature is not null) return _interopFeature as T;
            if (_device.GetInteropInfo() is { } info)
            {
                _interopFeature = new BackendGpuInteropFeature(this, info);
                return _interopFeature as T;
            }
            return null;
        }
        return base.GetFeature<T>();
    }

    public override string Name => "GPU (" + _device.Api + ")";

    MaskAtlas EnsureLcdAtlas()
    {
        if (_lcdAtlas is null)
        {
            int pageSize = Math.Min(_atlas.PageSize, 512);
            _lcdAtlas = new MaskAtlas(_device, pageSize, maxPages: 2, format: GpuTextureFormat.Rgba8Unorm);
            _lcdAtlas.BeginFrame(_frame, _retainSince);
        }
        return _lcdAtlas;
    }

    public override BackendCapabilities Capabilities =>
        BackendCapabilities.Gpu | BackendCapabilities.RetainedLayers | BackendCapabilities.BlurFilter |
        BackendCapabilities.BackdropFilter | BackendCapabilities.ColorGlyphs | BackendCapabilities.AdvancedBlendModes |
        (_device.Api == "Direct3D 11" ? BackendCapabilities.ScrollShift : BackendCapabilities.None) |
        (_device.Api is "Direct3D 11" or "Metal" ? BackendCapabilities.SurfaceDamage : BackendCapabilities.None) |
        (_device.Capabilities.SupportsDualSourceBlend ? BackendCapabilities.SubpixelText : BackendCapabilities.None);

    public GpuDevice Device => _device;

    public override RenderTarget CreateRenderTarget(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        ThrowIfDisposed();
        return new GpuSurfaceRenderTarget(this, _device.CreateSwapchain(surface), surface.Scale, surface.GetFeature<ISoftwareLcdTextSurface>());
    }

    /// <summary>直接用已创建的交换链创建渲染目标（平台窗口尚未提供本设备能识别的 <see cref="NativeSurface"/> 特性时使用）。</summary>
    public GpuRenderTarget CreateRenderTarget(GpuSwapchain swapchain, double scale) => CreateRenderTarget(swapchain, scale, lcdSurface: null);

    /// <summary>
    /// 直接用已创建的交换链创建渲染目标，并按 <paramref name="lcdSurface"/> 报告的子像素排列绘制 LCD 文字。
    /// 自行创建交换链的平台后端应传入 <c>surface.GetFeature&lt;ISoftwareLcdTextSurface&gt;()</c>，否则窗口文字始终是灰度抗锯齿。
    /// </summary>
    public GpuRenderTarget CreateRenderTarget(GpuSwapchain swapchain, double scale, ISoftwareLcdTextSurface? lcdSurface)
    {
        ThrowIfDisposed();
        return new GpuSurfaceRenderTarget(this, swapchain, scale, lcdSurface);
    }

    public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale)
    {
        ThrowIfDisposed();
        return new GpuOffscreenRenderTarget(this, size, scale);
    }

    /// <summary>丢弃全部设备资源；图集条目、查找表与离屏纹理在下一帧按需重建。</summary>
    /// <remarks>
    /// 外部互操作保持可用，经 <see cref="GpuInteropFeature.ResourcesInvalidated"/> 通知使用方重新导入纹理；
    /// 只有真正的设备丢失与后端释放才触发 <see cref="GpuInteropFeature.ContextLost"/>。
    /// </remarks>
    public override void InvalidateDeviceResources() => InvalidateDeviceResources(contextLost: false);

    void OnDeviceLost() => InvalidateDeviceResources(contextLost: true);

    void InvalidateDeviceResources(bool contextLost)
    {
        Interlocked.Increment(ref _deviceGeneration);
        // 先通知再释放：处理器看到的导入纹理已失效、后端仍完整；释放过程中在已丢失的设备上抛出也不会漏掉通知。
        if (contextLost) _interopFeature?.NotifyContextLost();
        else _interopFeature?.NotifyResourcesInvalidated();
        SurfaceCopiesReleased?.Invoke();
        _pendingConsumedFrames.Clear();
        _atlas.Clear();
        _lcdAtlas?.Clear();
        _luts.Clear();
        _paths.Clear();
        _glyphs.Clear();
        _recorder.ClearShadowSlots();
        _images.Clear();
        _layerCache.Clear();
        _resolvedLayers.Clear();
        _lastAtlasEvictions = _atlas.Evictions;
        _lastLcdAtlasEvictions = _lcdAtlas?.Evictions ?? 0;
        _backdrops.Clear();
        _largeShadows.Clear();
        _pool.Dispose();
        _encoder.Dispose();
    }

    /// <summary>
    /// 回收空闲或可重建的 GPU / CPU 缓存资源以降低内存占用。
    /// <paramref name="aggressive"/> 为 <c>true</c> 时先等待 GPU 队列空闲，再释放全部保留层、离屏纹理池、临时目标拷贝纹理、
    /// 大裁剪/临时图集池、图片纹理、路径与阴影缓存；后续帧按需重建，渲染输出保持一致。
    /// </summary>
    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed) return;
        if (aggressive)
        {
            _device.WaitIdle();
            SurfaceCopiesReleased?.Invoke();
        }
        _layerCache.Trim(_frame, aggressive);
        _pool.TrimAllIdle(includeRecent: aggressive);
        _encoder.TrimTransientTextures(includeRecent: aggressive);
        _atlas.Trim(aggressive);
        _lcdAtlas?.Trim(aggressive);
        _images.Trim(aggressive);
        if (aggressive)
        {
            _backdrops.Clear();
            _largeShadows.Clear();
            _paths.Clear();
            _recorder.ClearShadowSlots();
            FrameRecorder.ClearPathWorkers();
        }
        SyncAtlasEvictions();
        // 必须在上面的缓存释放纹理之后：设备要把这些纹理占用的内存一并归还给系统。
        _device.TrimMemory(aggressive);
    }

    /// <summary>诊断：图集页数、缓存条目数等。</summary>
    public GpuBackendStatistics Statistics => new(_atlas.Pages.Count, _atlas.Evictions, _glyphs.Count, _paths.Count, _luts.PageCount, _pool.Count)
    {
        ImageTextures = _images.Count,
        ImageTextureBytes = _images.Bytes,
        ImageTexturesCreated = _images.Builds,
        RetainedLayers = _layerCache.Count,
        RetainedLayerBytes = _layerCache.Bytes,
        RetainedLayerHits = _retainedLayerHits,
        RetainedLayerMisses = _retainedLayerMisses,
        RetainedBackdrops = _backdrops.Count,
        RetainedBackdropBytes = _backdrops.Bytes,
        RetainedBackdropHits = _backdrops.Hits,
        RetainedBackdropRenders = _backdrops.Renders,
        RetainedShadows = _largeShadows.Count,
        RetainedShadowBytes = _largeShadows.Bytes,
        RetainedShadowHits = _largeShadows.Hits,
        RetainedShadowRenders = _largeShadows.Renders,
    };

    /// <inheritdoc />
    public override void ConfigureCacheOptions(RenderCacheOptions options)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (_disposed) return;

        long? imageBudget = options.MaxGpuImageCacheBytes;
        long? layerBudget = options.MaxGpuLayerCacheBytes;
        if (options.MaxGpuResourceBytes is long total && total > 0)
        {
            imageBudget ??= Math.Max(1L << 20, (total * 3) / 5);
            layerBudget ??= Math.Max(1L << 20, total - imageBudget.Value);
        }

        if (imageBudget is long img && img > 0) _images.SetBudgetBytes(img);
        if (layerBudget is long lyr && lyr > 0) _layerCache.SetBudgetBytes(lyr, _frame);
        if (options.MaxGlyphCacheBytes is long glyph && glyph > 0) _glyphs.SetMaxBytes(glyph);
        if (options.UseNativeGlyphRasterization is bool native && native != _recorder.UseNativeGlyphRasterization)
        {
            _recorder.UseNativeGlyphRasterization = native;
            _glyphs.Clear();   // 已缓存的掩码由另一种光栅器生成
        }
    }

    /// <inheritdoc />
    public override RenderCacheMetrics? GetCacheMetrics()
    {
        if (_disposed) return null;
        return new RenderCacheMetrics
        {
            TotalTextureBytes = _images.Bytes + _layerCache.Bytes + _backdrops.Bytes + _largeShadows.Bytes,
            ImageCacheBytes = _images.Bytes,
            ImageCacheBudgetBytes = _images.CurrentBudgetBytes,
            RetainedLayerBytes = _layerCache.Bytes,
            RetainedLayerBudgetBytes = _layerCache.BudgetBytes,
            GlyphCacheBytes = _glyphs.Bytes,
            GlyphCacheBudgetBytes = _glyphs.MaxBytes,
        };
    }

    internal void NotifyPendingConsumedFrames()
    {
        if (_pendingConsumedFrames.Count == 0) return;
        for (int i = 0; i < _pendingConsumedFrames.Count; i++)
            _pendingConsumedFrames[i].NotifyConsumed();
        _pendingConsumedFrames.Clear();
    }

    internal void ClearPendingConsumedFrames() => _pendingConsumedFrames.Clear();

    /// <summary>命令已提交：本帧渲染的保留结果确实写进了纹理。</summary>
    internal void NotifySubmitted() => _retainedUnsubmitted = false;

    /// <summary>新的一帧开始：上一帧的命令若没有提交，它渲染的保留结果不可信。</summary>
    void DiscardUnsubmittedRetained()
    {
        if (!_retainedUnsubmitted) return;
        _retainedUnsubmitted = false;
        _backdrops.Invalidate();
        _largeShadows.Invalidate();
    }

    void CollectConsumedFrames()
    {
        var consumed = _encoder.ConsumedFrames;
        for (int i = 0; i < consumed.Count; i++)
            _pendingConsumedFrames.Add(consumed[i]);
    }

    void SyncAtlasEvictions()
    {
        long evictions = _atlas.Evictions;
        long lcdEvictions = _lcdAtlas?.Evictions ?? 0;
        if (evictions == _lastAtlasEvictions && lcdEvictions == _lastLcdAtlasEvictions) return;
        _lastAtlasEvictions = evictions;
        _lastLcdAtlasEvictions = lcdEvictions;
        _paths.PruneInvalid();
        _glyphs.ClearInvalidSlots();
        _recorder.PruneShadowSlots(_frame, retainSince: _retainSince);
    }

    /// <summary>新的一帧：推进帧号并让各缓存开始计龄。<paramref name="retainSince"/> 见 <see cref="MaskAtlas.BeginFrame"/>。</summary>
    void BeginFrame(long retainSince = long.MaxValue)
    {
        _frame++;
        _retainSince = retainSince;
        _atlas.BeginFrame(_frame, retainSince);
        _lcdAtlas?.BeginFrame(_frame, retainSince);
        SyncAtlasEvictions();
        _glyphs.NextEpoch();
        _luts.BeginFrame(_frame);
        _images.BeginFrame(_frame, retainSince);
    }

    void EndFrame()
    {
        _atlas.EndFrame();
        _lcdAtlas?.EndFrame();
        SyncAtlasEvictions();
        _recorder.PruneShadowSlots(_frame, 120, _retainSince);
        _layerCache.EndFrame(_frame);
        _pool.ReturnAll();
        _pool.Trim(_frame, PooledTextureIdleFrames);
    }

    /// <summary>
    /// 编码中途失败（例如显存不足时创建图层纹理）：图集与查找表的脏区已经录进了调用方将要丢弃的命令列表，
    /// CPU 端却认为它们已在 GPU 上。丢弃这些缓存的设备内容，下一帧重新光栅化并上传（字形掩码保留 CPU 字节，随页代数失效后重传）。
    /// </summary>
    void DiscardFrame()
    {
        _pendingConsumedFrames.Clear();
        _atlas.Clear();
        _lcdAtlas?.Clear();
        _luts.Clear();
        _paths.Clear();
        _glyphs.ClearInvalidSlots();
        _recorder.ClearShadowSlots();
        _images.Clear();
        _lastAtlasEvictions = _atlas.Evictions;
        _lastLcdAtlasEvictions = _lcdAtlas?.Evictions ?? 0;
        _pool.ReturnAll();
    }

    GpuFrameMetrics CollectStats(TimeSpan record, TimeSpan encode) => new()
    {
        RecordTime = record,
        EncodeTime = encode,
        Instances = _graph.TotalInstanceCount,
        Layers = _graph.Layers.Count,
        DrawCalls = _encoder.DrawCalls,
        RenderPasses = _encoder.RenderPasses,
        DstCopies = _encoder.DstCopies,
        UploadBytes = _encoder.UploadBytes,
        PathMasksRasterized = _recorder.PathMasksRasterized,
        GlyphsRasterized = _recorder.GlyphsRasterized,
    };

    /// <summary>录制并编码一帧到 <paramref name="texture"/>。<paramref name="area"/> 小于整个目标时只重画该区域（目标原有内容保留）。</summary>
    internal GpuFrameMetrics RenderFrame(GpuCommandList commands, DisplayList list, GpuTexture texture, double scale, PixelRect area, Color clear, VisualSlotTable? visualSlots = null, LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown)
    {
        ReadOnlySpan<PixelRect> areas = stackalloc PixelRect[] { area.Intersect(new PixelRect(0, 0, texture.Width, texture.Height)) };
        return RenderFrame(commands, list, texture, scale, areas, clear, visualSlots, lcdGeometry);
    }

    /// <summary>
    /// 录制并编码一帧到 <paramref name="texture"/>，只重画 <paramref name="areas"/>（在目标之内且互不相交；单个覆盖整个目标的区域即整帧重画）。
    /// </summary>
    internal GpuFrameMetrics RenderFrame(GpuCommandList commands, DisplayList list, GpuTexture texture, double scale, ReadOnlySpan<PixelRect> areas, Color clear, VisualSlotTable? visualSlots = null, LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown)
    {
        ThrowIfDisposed();
        if (list is null) throw new ArgumentNullException(nameof(list));
        _pendingConsumedFrames.Clear();
        DiscardUnsubmittedRetained();
        long startTicks = Stopwatch.GetTimestamp();
        BeginFrame();
        var full = new PixelRect(0, 0, texture.Width, texture.Height);
        bool partial = areas.Length != 1 || areas[0] != full;
        TimeSpan record;
        try
        {
            _recorder.Record(list, _graph, full, areas, scale, _frame, partial ? clear : null, targetOpaque: !partial && clear.A >= 1f, visualSlots: visualSlots, lcdGeometry: lcdGeometry, background: clear);
            record = ElapsedSince(startTicks);
            _retainedUnsubmitted = true;
            _encoder.Encode(commands, _graph, texture, partial ? GpuLoadAction.Load : GpuLoadAction.Clear, clear, _atlas, _luts, _frame, _images, _lcdAtlas);
            CollectConsumedFrames();
        }
        catch
        {
            DiscardFrame();
            throw;
        }
        EndFrame();
        return CollectStats(record, ElapsedSince(startTicks) - record);
    }

    /// <summary>
    /// 延迟获取交换链纹理的表面渲染：先在 CPU 上完成 <see cref="FrameRecorder.Record"/>，
    /// 再调用 <see cref="GpuSwapchain.AcquireNextTexture"/> 并编码提交。
    /// 这样 Metal 等交换链的 <c>nextDrawable</c> 不会在 CPU 录制期间过早持有可绘制纹理或阻塞主线程；
    /// 若交换链给出的纹理尺寸与预录尺寸不一致，自动按实际尺寸重录后再编码。
    /// <para>
    /// 给出 <paramref name="copy"/> 时画进窗口画面的常驻副本，再整块搬进交换链图像；尺寸不一致时本帧直接画进交换链图像，
    /// <paramref name="copyReusable"/> 为 false，副本的内容不再与窗口一致。
    /// </para>
    /// </summary>
    internal bool TryRenderSurfaceFrame(
        GpuSwapchain swapchain,
        DisplayList list,
        double scale,
        Color clear,
        VisualSlotTable? visualSlots,
        out GpuCommandList? commands,
        out GpuFrameMetrics stats,
        out bool copyReusable,
        LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown,
        SurfaceCopyUpdate copy = default)
    {
        ThrowIfDisposed();
        if (list is null) throw new ArgumentNullException(nameof(list));
        commands = null;
        stats = default;
        copyReusable = false;

        var expectedSize = swapchain.Size;
        if (expectedSize.IsEmpty)
        {
            // 例如 Vulkan 在首次 AcquireNextTexture 时惰性绑定表面并确定尺寸，沿用原路径
            int immediateGeneration = DeviceGeneration;
            var immediateTexture = swapchain.AcquireNextTexture();
            if (!IsCurrentGeneration(immediateGeneration))
                throw new GpuException("GPU device resources were invalidated while acquiring the swapchain texture.");
            if (immediateTexture is null) return false;
            commands = _device.BeginCommands();
            try
            {
                if (!IsCurrentGeneration(immediateGeneration))
                    throw new GpuException("GPU device resources were invalidated before encoding the frame.");
                stats = RenderFrame(commands, list, immediateTexture, scale, new PixelRect(0, 0, immediateTexture.Width, immediateTexture.Height), clear, visualSlots, lcdGeometry);
                return true;
            }
            catch
            {
                commands.Dispose();
                commands = null;
                throw;
            }
        }

        _pendingConsumedFrames.Clear();
        DiscardUnsubmittedRetained();
        int generation = DeviceGeneration;
        long recordStart = Stopwatch.GetTimestamp();
        var target = copy.Texture;
        bool partial = target is not null && !copy.Areas.IsEmpty;
        BeginFrame(partial ? copy.RetainSince : long.MaxValue);
        var full = new PixelRect(0, 0, expectedSize.Width, expectedSize.Height);
        bool targetOpaque = clear.A >= 1f;
        TimeSpan record;
        try
        {
            if (partial)
                _recorder.Record(list, _graph, full, copy.Areas, scale, _frame, clear, visualSlots: visualSlots, lcdGeometry: lcdGeometry, background: clear, retainSince: copy.RetainSince);
            else
                _recorder.Record(list, _graph, full, full, scale, _frame, null, targetOpaque: targetOpaque, visualSlots: visualSlots, lcdGeometry: lcdGeometry, background: clear);
            record = ElapsedSince(recordStart);

            if (target is null && swapchain is ISolidFrameSurface surface
                && _graph.InstanceCount > 0 && _graph.InstanceCount <= surface.PendingSolidInstanceLimit
                && FrameEncoder.GetSingleSolidDraw(_graph, expectedSize) is not null && _graph.CanUseSolidQuads())
                surface.EnableSolidFrames();
            var texture = swapchain.AcquireNextTexture();
            if (!IsCurrentGeneration(generation))
                throw new GpuException("GPU device resources were invalidated while acquiring the swapchain texture.");
            if (texture is null)
            {
                // 未取得可绘制纹理（窗口不可见或超时）：仅回收本帧临时专用页；
                // 常规图集页 / 渐变 LUT / 图片缓存的脏区保留到下一次成功提交的帧一并上传。
                EndFrame();
                return false;
            }

            if (texture.Size != expectedSize)
            {
                // 窗口缩放竞争或交换链重建导致实际纹理尺寸变化：回收预录的临时页并按真实尺寸重录
                _atlas.EndFrame();
                _lcdAtlas?.EndFrame();
                _pool.ReturnAll();
                target = null;
                partial = false;
                long reRecordStart = Stopwatch.GetTimestamp();
                var actualFull = new PixelRect(0, 0, texture.Width, texture.Height);
                _recorder.Record(list, _graph, actualFull, actualFull, scale, _frame, null, targetOpaque: targetOpaque, visualSlots: visualSlots, lcdGeometry: lcdGeometry, background: clear);
                record += ElapsedSince(reRecordStart);
            }

            commands = _device.BeginCommands();
            // BeginCommands 可能在回收上一帧失败提交（如 Metal OOM）时同步触发 DeviceLost，
            // 使本帧预录的渲染图纹理、常驻副本（target）及编码器全部失效；此时必须中止当前帧并交由上层回退，避免绑定已释放的原生纹理。
            if (!IsCurrentGeneration(generation))
                throw new GpuException("GPU device resources were invalidated while acquiring a command list.");
            long encodeStart = Stopwatch.GetTimestamp();
            if (partial && copy.Shift is { } shift) ShiftPixels(commands, target!, shift, swapchain.SupportsCopy ? texture : null);
            _retainedUnsubmitted = true;
            _encoder.Encode(commands, _graph, target ?? texture, partial ? GpuLoadAction.Load : GpuLoadAction.Clear, clear, _atlas, _luts, _frame, _images, _lcdAtlas);
            CollectConsumedFrames();
            if (target is not null)
            {
                if (swapchain.SupportsCopy) commands.CopyTexture(target, full, texture, 0, 0);
                else _encoder.DrawTexture(commands, target, texture);
                // 局部重画会改变文字的抗锯齿方式时，下一帧不从这份副本接着画
                copyReusable = !_recorder.TextDependsOnWholeFrame;
            }
            stats = CollectStats(record, ElapsedSince(encodeStart));
        }
        catch
        {
            commands?.Dispose();
            commands = null;
            copyReusable = false;
            DiscardFrame();
            throw;
        }
        EndFrame();
        return true;
    }

    /// <summary>把纹理里的一块像素平移到新位置。同一资源内重叠的复制没有定义，经 <paramref name="scratch"/>（同尺寸，内容可覆盖）或离屏纹理中转。</summary>
    void ShiftPixels(GpuCommandList commands, GpuTexture texture, in FramebufferShift shift, GpuTexture? scratch)
    {
        var source = shift.Source;
        if (scratch is not null)
        {
            commands.CopyTexture(texture, source, scratch, source.X, source.Y);
            commands.CopyTexture(scratch, source, texture, source.X + shift.Dx, source.Y + shift.Dy);
            return;
        }
        var rented = _pool.Rent(source.Width, source.Height, texture.Format, _frame);
        commands.CopyTexture(texture, source, rented, 0, 0);
        commands.CopyTexture(rented, new PixelRect(0, 0, source.Width, source.Height), texture, source.X + shift.Dx, source.Y + shift.Dy);
        _pool.Return(rented);
    }

    /// <summary>使用保留层缓存合成一帧 <see cref="SceneFrame"/> 到 <paramref name="texture"/>。</summary>
    internal GpuFrameMetrics RenderSceneFrame(GpuCommandList commands, SceneFrame frame, GpuTexture texture, PixelRect area, Color clear)
    {
        ThrowIfDisposed();
        if (frame is null) throw new ArgumentNullException(nameof(frame));

        if (NeedsSceneFallback(frame.Root, 1.0, frame.Scale, _device.Capabilities.MaxTextureSize, false))
            return RenderFrame(commands, frame.Flatten(), texture, frame.Scale, area, clear);

        _pendingConsumedFrames.Clear();
        DiscardUnsubmittedRetained();
        _frame++;
        _retainSince = long.MaxValue;
        long startTicks = Stopwatch.GetTimestamp();
        _atlas.BeginFrame(_frame);
        SyncAtlasEvictions();
        _glyphs.NextEpoch();
        _luts.BeginFrame(_frame);
        _images.BeginFrame(_frame);

        var full = new PixelRect(0, 0, texture.Width, texture.Height);
        area = area.Intersect(full);
        bool partial = area != full;

        var resolved = _resolvedLayers;
        resolved.Clear();
        int pathMasks = 0, glyphs = 0;
        long uploadBytes = 0;
        int drawCalls = 0, renderPasses = 0, dstCopies = 0;

        try
        {
            PrepareRetainedLayers(commands, frame.Root, frame.Scale, resolved,
                ref pathMasks, ref glyphs, ref uploadBytes, ref drawCalls, ref renderPasses, ref dstCopies);

            _graph.Reset(full);
            var rootCtm = Matrix3x2.CreateScale((float)frame.Scale);
            CompositeLayerNode(frame.Root, rootCtm, area, null, 1f, resolved);
            var record = ElapsedSince(startTicks);

            _retainedUnsubmitted = true;
            _encoder.Encode(commands, _graph, texture, partial ? GpuLoadAction.Load : GpuLoadAction.Clear, clear, _atlas, _luts, _frame, _images);
            CollectConsumedFrames();
            drawCalls += _encoder.DrawCalls;
            renderPasses += _encoder.RenderPasses;
            dstCopies += _encoder.DstCopies;
            uploadBytes += _encoder.UploadBytes;

            _atlas.EndFrame();
            SyncAtlasEvictions();
            _recorder.PruneShadowSlots(_frame, 120);
            _layerCache.EndFrame(_frame);
            _pool.ReturnAll();
            _pool.Trim(_frame, PooledTextureIdleFrames);

            var total = ElapsedSince(startTicks);
            int layerCount = resolved.Count;
            return new GpuFrameMetrics
            {
                RecordTime = record,
                EncodeTime = total - record,
                Instances = _graph.TotalInstanceCount,
                Layers = layerCount,
                DrawCalls = drawCalls,
                RenderPasses = renderPasses,
                DstCopies = dstCopies,
                UploadBytes = uploadBytes,
                PathMasksRasterized = pathMasks,
                GlyphsRasterized = glyphs,
            };
        }
        catch
        {
            _pendingConsumedFrames.Clear();
            _atlas.Clear();
            _luts.Clear();
            _paths.Clear();
            _glyphs.ClearInvalidSlots();
            _recorder.ClearShadowSlots();
            _images.Clear();
            _layerCache.Clear();
            _lastAtlasEvictions = _atlas.Evictions;
            _pool.ReturnAll();
            throw;
        }
        finally
        {
            resolved.Clear();
        }
    }

    void PrepareRetainedLayers(
        GpuCommandList commands,
        LayerNode node,
        double accumulatedScale,
        Dictionary<LayerId, GpuLayerCache.Entry> resolved,
        ref int pathMasks,
        ref int glyphs,
        ref long uploadBytes,
        ref int drawCalls,
        ref int renderPasses,
        ref int dstCopies)
    {
        double deviceScale = accumulatedScale * node.Props.Transform.M11;
        var content = GetOwnContent(node);
        if (content is not null && !content.IsEmpty)
        {
            var contentRect = GetOwnContentRect(node, content);
            if (!contentRect.IsEmpty)
            {
                int pw = Math.Max(1, PixelLength(contentRect.Width * deviceScale));
                int ph = Math.Max(1, PixelLength(contentRect.Height * deviceScale));
                if (_layerCache.TryGet(node.Id, content, contentRect, deviceScale, _frame, out var cached))
                {
                    _retainedLayerHits++;
                    resolved[node.Id] = cached;
                }
                else
                {
                    _retainedLayerMisses++;
                    var layerTex = _device.CreateTexture(new GpuTextureDesc(
                        pw, ph, GpuTextureFormat.Rgba8Unorm,
                        GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled,
                        "AwAUI retained layer"));
                    var translated = BuildTranslatedList(content, -contentRect.X, -contentRect.Y);
                    var layerFull = new PixelRect(0, 0, pw, ph);
                    _recorder.Record(translated, _graph, layerFull, layerFull, deviceScale, _frame, null);
                    _retainedUnsubmitted = true;
                    _encoder.Encode(commands, _graph, layerTex, GpuLoadAction.Clear, Color.Transparent, _atlas, _luts, _frame, _images);
                    CollectConsumedFrames();
                    pathMasks += _recorder.PathMasksRasterized;
                    glyphs += _recorder.GlyphsRasterized;
                    uploadBytes += _encoder.UploadBytes;
                    drawCalls += _encoder.DrawCalls;
                    renderPasses += _encoder.RenderPasses;
                    dstCopies += _encoder.DstCopies;
                    resolved[node.Id] = _layerCache.Store(node.Id, layerTex, content, contentRect, deviceScale, _frame);
                }
            }
        }

        for (int i = 0; i < node.Children.Count; i++)
            PrepareRetainedLayers(commands, node.Children[i], deviceScale, resolved,
                ref pathMasks, ref glyphs, ref uploadBytes, ref drawCalls, ref renderPasses, ref dstCopies);
    }

    void CompositeLayerNode(
        LayerNode node,
        in Matrix3x2 parentCtm,
        PixelRect clipBounds,
        GpuClipShape? roundClip,
        float parentOpacity,
        Dictionary<LayerId, GpuLayerCache.Entry> resolved)
    {
        var props = node.Props;
        var nodeCtm = props.Transform.IsIdentity ? parentCtm : props.Transform * parentCtm;

        if (node.Clip is { } clip)
        {
            var devRect = clip.Rect.TransformBounds(nodeCtm);
            clipBounds = clipBounds.Intersect(PixelRect.RoundOut(devRect));
            if (clipBounds.IsEmpty) return;

            if (!clip.IsRect || !IsIntegerRect(devRect))
            {
                float sx = nodeCtm.M11;
                float sy = nodeCtm.M22;
                roundClip = new GpuClipShape
                {
                    Rect = new Vector4(devRect.Left, devRect.Top, devRect.Right, devRect.Bottom),
                    RadiiX = new Vector4(clip.TopLeft.Width * sx, clip.TopRight.Width * sx, clip.BottomRight.Width * sx, clip.BottomLeft.Width * sx),
                    RadiiY = new Vector4(clip.TopLeft.Height * sy, clip.TopRight.Height * sy, clip.BottomRight.Height * sy, clip.BottomLeft.Height * sy),
                    Flags = Vector4.Zero,
                };
            }
        }

        float opacity = parentOpacity * ClampOpacity(props.Opacity);
        if (opacity <= 0f) return;

        var scroll = props.ScrollOffset;
        var contentCtm = (scroll.X != 0 || scroll.Y != 0)
            ? Matrix3x2.CreateTranslation(-scroll.X, -scroll.Y) * nodeCtm
            : nodeCtm;

        if (resolved.TryGetValue(node.Id, out var entry))
        {
            var topLeft = entry.ContentRect.TopLeft.Transform(contentCtm);
            int destX = (int)Math.Round(topLeft.X);
            int destY = (int)Math.Round(topLeft.Y);
            var layerRect = new PixelRect(destX, destY, entry.Texture.Width, entry.Texture.Height);
            var drawBounds = layerRect.Intersect(clipBounds);
            if (!drawBounds.IsEmpty)
            {
                int clipSlot = roundClip is { } rc ? _graph.AddClipShape(rc) + 1 : 0;
                int index = _graph.Add(new GpuQuadInstance
                {
                    Bounds = new Vector4(drawBounds.X, drawBounds.Y, drawBounds.Right, drawBounds.Bottom),
                    Color = new Vector4(opacity, 0, 0, 0),
                    Texture = new Vector4(-layerRect.X, -layerRect.Y, 0, 0),
                    Clip = new Vector4(0, 0, 0, clipSlot),
                    Kinds = new QuadKinds { Shape = QuadShape.Layer },
                });
                var ft = _graph.RentTarget(layerRect, entry.Texture);
                ft.Retained = true;
                _graph.Main.Ops.Add(_graph.RentDrawOp(index, 1, ft, default, null, GpuBlendState.PremultipliedOver, bounds: drawBounds));
            }
        }

        for (int i = 0; i < node.Children.Count; i++)
            CompositeLayerNode(node.Children[i], contentCtm, clipBounds, roundClip, opacity, resolved);
    }

    static bool NeedsSceneFallback(LayerNode node, double accumulatedScale, double frameScale, int maxTextureSize, bool hasRoundClip)
    {
        var transform = node.Props.Transform;
        if (!transform.IsScaleTranslate()) return true;

        float scaleX = transform.M11;
        float scaleY = transform.M22;
        if (float.IsNaN(scaleX) || float.IsInfinity(scaleX) || float.IsNaN(scaleY) || float.IsInfinity(scaleY)
            || float.IsNaN(transform.M31) || float.IsInfinity(transform.M31)
            || float.IsNaN(transform.M32) || float.IsInfinity(transform.M32))
            return true;
        if (!(scaleX > 0) || scaleX != scaleY) return true;

        if (node is BackdropLayer) return true;
        if (node is SurfaceLayer surface && surface.Surface is not null) return true;
        if (node is EffectLayer effect && (effect.Filter is not null || effect.BlendMode != BlendMode.SrcOver || effect.Mask is not null))
            return true;
        if (ClampOpacity(node.Props.Opacity) < 1f && node.Children.Count > 0) return true;

        if (node.Clip is { IsRect: false })
        {
            if (hasRoundClip) return true;
            hasRoundClip = true;
        }

        double deviceScale = accumulatedScale * scaleX;
        var content = GetOwnContent(node);
        if (content is not null && !content.IsEmpty)
        {
            var contentRect = GetOwnContentRect(node, content);
            if (!contentRect.IsEmpty)
            {
                int pw = PixelLength(contentRect.Width * frameScale * deviceScale);
                int ph = PixelLength(contentRect.Height * frameScale * deviceScale);
                if (pw > maxTextureSize || ph > maxTextureSize) return true;
            }
        }

        for (int i = 0; i < node.Children.Count; i++)
            if (NeedsSceneFallback(node.Children[i], deviceScale, frameScale, maxTextureSize, hasRoundClip))
                return true;

        return false;
    }

    static DisplayList? GetOwnContent(LayerNode node) =>
        node switch
        {
            ContentLayer content => content.Content,
            SurfaceLayer surface => surface.Fallback,
            _ => null,
        };

    static Rect GetOwnContentRect(LayerNode node, DisplayList content)
    {
        var contentBounds = content.Bounds;
        if (contentBounds.IsEmpty || !contentBounds.IsFinite) return node.Bounds;
        return node.Bounds.Union(contentBounds);
    }

    static DisplayList BuildTranslatedList(DisplayList content, float dx, float dy)
    {
        if (dx == 0 && dy == 0) return content;
        using var context = new DrawingContext();
        context.Translate(dx, dy);
        context.DrawDisplayList(content);
        return context.Finish();
    }

    static int PixelLength(double value)
    {
        if (!(value > 0)) return 0;
        if (value >= int.MaxValue) return int.MaxValue;
        return (int)Math.Ceiling(value);
    }

    static float ClampOpacity(float value)
    {
        if (float.IsNaN(value)) return 1f;
        if (value <= 0f) return 0f;
        return value >= 1f ? 1f : value;
    }

    static bool IsIntegerRect(in Rect r) =>
        r.Left == Math.Floor(r.Left) && r.Top == Math.Floor(r.Top)
        && r.Right == Math.Floor(r.Right) && r.Bottom == Math.Floor(r.Bottom);

    static TimeSpan ElapsedSince(long startTicks) =>
        new((long)((Stopwatch.GetTimestamp() - startTicks) * StopwatchTickToTimeSpanTick));

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuRenderBackend));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _device.DeviceLost -= OnDeviceLost;
        _device.WaitIdle();
        InvalidateDeviceResources(contextLost: true);
        if (_ownsDevice) _device.Dispose();
    }
}

// 每帧先按值记录。只有诊断调用方读取 LastFrameStats 时才创建可跨帧保留的对象。
internal struct GpuFrameMetrics
{
    public TimeSpan RecordTime;
    public TimeSpan EncodeTime;
    public TimeSpan? GpuTime;
    public int Instances;
    public int DrawCalls;
    public int RenderPasses;
    public int Layers;
    public int DstCopies;
    public long UploadBytes;
    public int PathMasksRasterized;
    public int GlyphsRasterized;

    public readonly GpuFrameStats Snapshot() => new()
    {
        RecordTime = RecordTime,
        EncodeTime = EncodeTime,
        GpuTime = GpuTime,
        Instances = Instances,
        DrawCalls = DrawCalls,
        RenderPasses = RenderPasses,
        Layers = Layers,
        DstCopies = DstCopies,
        UploadBytes = UploadBytes,
        PathMasksRasterized = PathMasksRasterized,
        GlyphsRasterized = GlyphsRasterized,
    };
}

/// <summary>一帧的统计（诊断与性能测量）。</summary>
public sealed class GpuFrameStats
{
    /// <summary>解释 DisplayList、准备图集与合批的 CPU 时间。</summary>
    public TimeSpan RecordTime { get; internal set; }

    /// <summary>上传与命令编码的 CPU 时间（不含提交）。</summary>
    public TimeSpan EncodeTime { get; internal set; }

    /// <summary>GPU 执行时间；命令尚未执行完毕或设备不支持时为 null（见 <see cref="GpuRenderTarget.WaitForGpu"/>）。</summary>
    public TimeSpan? GpuTime { get; internal set; }

    public int Instances { get; internal set; }
    public int DrawCalls { get; internal set; }
    public int RenderPasses { get; internal set; }
    public int Layers { get; internal set; }
    public int DstCopies { get; internal set; }
    public long UploadBytes { get; internal set; }
    public int PathMasksRasterized { get; internal set; }
    public int GlyphsRasterized { get; internal set; }

    public override string ToString() =>
        $"record {RecordTime.TotalMilliseconds:F2} ms, encode {EncodeTime.TotalMilliseconds:F2} ms, gpu {(GpuTime is { } g ? g.TotalMilliseconds.ToString("F2") + " ms" : "n/a")}, " +
        $"{Instances} instances, {DrawCalls} draws, {RenderPasses} passes, {Layers} layers, {DstCopies} dst copies, {UploadBytes / 1024} KB uploaded, " +
        $"{PathMasksRasterized} path masks, {GlyphsRasterized} glyphs rasterized";
}

/// <summary>后端级的资源统计。</summary>
public readonly struct GpuBackendStatistics
{
    public GpuBackendStatistics(int atlasPages, long atlasEvictions, int glyphs, int pathMasks, int lutPages, int pooledTextures)
    {
        AtlasPages = atlasPages;
        AtlasEvictions = atlasEvictions;
        CachedGlyphs = glyphs;
        CachedPathMasks = pathMasks;
        GradientLutPages = lutPages;
        PooledTextures = pooledTextures;
    }

    public int AtlasPages { get; }
    public long AtlasEvictions { get; }
    public int CachedGlyphs { get; }
    public int CachedPathMasks { get; }
    public int GradientLutPages { get; }
    public int PooledTextures { get; }

    /// <summary>缓存中的位图纹理数（DrawImage）。</summary>
    public int ImageTextures { get; init; }

    /// <summary>位图纹理占用的字节数。</summary>
    public long ImageTextureBytes { get; init; }

    /// <summary>累计新建的位图纹理数（命中缓存时不增加）。</summary>
    public long ImageTexturesCreated { get; init; }

    /// <summary>缓存中的保留层纹理数。</summary>
    public int RetainedLayers { get; init; }

    /// <summary>保留层纹理占用的显存字节数。</summary>
    public long RetainedLayerBytes { get; init; }

    /// <summary>保留层缓存累计命中次数。</summary>
    public long RetainedLayerHits { get; init; }

    /// <summary>保留层缓存累计未命中（光栅化）次数。</summary>
    public long RetainedLayerMisses { get; init; }

    /// <summary>可跨帧复用的背景滤镜结果数。</summary>
    public int RetainedBackdrops { get; init; }

    /// <summary>背景滤镜结果占用的显存字节数。</summary>
    public long RetainedBackdropBytes { get; init; }

    /// <summary>背景没有变化、直接复用上次结果的累计次数。</summary>
    public long RetainedBackdropHits { get; init; }

    /// <summary>重新拷贝并执行背景滤镜的累计次数（只计可保留的）。</summary>
    public long RetainedBackdropRenders { get; init; }

    /// <summary>可跨帧复用的大阴影覆盖率纹理数。</summary>
    public int RetainedShadows { get; init; }

    /// <summary>大阴影覆盖率纹理占用的显存字节数。</summary>
    public long RetainedShadowBytes { get; init; }

    /// <summary>大阴影覆盖率纹理的累计复用次数。</summary>
    public long RetainedShadowHits { get; init; }

    /// <summary>渲染大阴影覆盖率纹理的累计次数。</summary>
    public long RetainedShadowRenders { get; init; }
}
