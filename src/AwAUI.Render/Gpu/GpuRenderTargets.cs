using System;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Scene;

namespace AwAUI.Render.Gpu;

/// <summary>GPU 后端的渲染目标封闭基类：提供每帧统计与等待 GPU 完成。</summary>
public closed class GpuRenderTarget : RenderTarget
{
    SceneTargetFeature? _sceneTarget;

    protected GpuRenderTarget(GpuRenderBackend backend) => Backend = backend;

    internal GpuRenderBackend Backend { get; }

    private protected GpuSubmission? LastSubmission;
    GpuFrameMetrics _metrics;
    GpuFrameStats? _snapshot;

    /// <summary>最近一帧的统计；<see cref="GpuFrameStats.GpuTime"/> 在 <see cref="WaitForGpu"/> 之后才有值。</summary>
    public GpuFrameStats? LastFrameStats => LastSubmission is null ? null : _snapshot ??= _metrics.Snapshot();

    public override T? GetFeature<T>() where T : class =>
        typeof(T) == typeof(SceneRenderTarget) ? (_sceneTarget ??= new SceneTargetFeature(this)) as T : base.GetFeature<T>();

    internal abstract void RenderScene(SceneFrame frame, in RenderOptions options);

    sealed class SceneTargetFeature : SceneRenderTarget
    {
        readonly GpuRenderTarget _owner;
        public SceneTargetFeature(GpuRenderTarget owner) => _owner = owner;
        public override void RenderScene(SceneFrame frame, in RenderOptions options) => _owner.RenderScene(frame, options);
    }

    /// <summary>等待最近一帧在 GPU 上执行完毕，并填入它的 GPU 时间。</summary>
    public void WaitForGpu()
    {
        if (LastSubmission is null) return;
        LastSubmission.Wait();
        _metrics.GpuTime = LastSubmission.GpuTime;
        if (_snapshot is not null) _snapshot.GpuTime = _metrics.GpuTime;
    }

    private protected void Submit(GpuCommandList commands, in GpuFrameMetrics stats)
    {
        try
        {
            LastSubmission = commands.Submit();
            Backend.NotifySubmitted();
            _metrics = stats;
            _snapshot = null;
        }
        catch
        {
            Backend.ClearPendingConsumedFrames();
            throw;
        }
        Backend.NotifyPendingConsumedFrames();
    }

    private protected bool CanUseScrollShift(DisplayList content, in RenderOptions options, PixelRect full)
    {
        if (options.Shift is not { IsEmpty: false } shift || options.Damage is null || content.HasBackdrop
            || (Backend.Capabilities & BackendCapabilities.ScrollShift) == 0
            || options.DamageRects is not { Count: > 0 and <= MaxAreas } rects
            || shift.Source.Intersect(full) != shift.Source
            || (long)shift.Source.X + shift.Dx < 0 || (long)shift.Source.Y + shift.Dy < 0
            || (long)shift.Source.Right + shift.Dx > full.Right || (long)shift.Source.Bottom + shift.Dy > full.Bottom)
        {
            return false;
        }
        for (int i = 0; i < rects.Count; i++)
            if (rects[i].IsEmpty || rects[i].Intersect(full) != rects[i])
                return false;
        return true;
    }

    /// <summary>一帧里分别重画的区域上限；分解得更细时按包围盒重画。</summary>
    private protected const int MaxAreas = 8;

    /// <summary>
    /// 本帧要重画的区域，写入 <paramref name="areas"/>（在 <paramref name="full"/> 之内、互不相交）并返回数量。
    /// 整帧重画时返回 0。
    /// </summary>
    private protected static int CollectAreas(in RenderOptions options, PixelRect full, bool shifted, Span<PixelRect> areas)
    {
        // 传入位移但无法搬移时，仅重绘 damage 会留下旧像素。
        if (options.Damage is not { } damage || (options.Shift is not null && !shifted)) return 0;
        int count = 0;
        if (options.DamageRects is { Count: > 0 and <= MaxAreas } rects)
        {
            for (int i = 0; i < rects.Count; i++)
                if (rects[i].Intersect(full) is { IsEmpty: false } rect) areas[count++] = rect;
        }
        else if (damage.Intersect(full) is { IsEmpty: false } rect)
        {
            areas[count++] = rect;
        }
        // 向外取整后相邻的矩形可能重叠：重叠处会画两遍，半透明内容因此变深
        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                if (areas[i].Intersect(areas[j]).IsEmpty) continue;
                areas[i] = areas[i].Union(areas[j]);
                areas[j] = areas[--count];
                i = -1;
                break;
            }
        }
        return count;
    }

    private protected static void ReadBack(GpuDevice device, GpuTexture texture, PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        rect = rect.Intersect(new PixelRect(0, 0, texture.Width, texture.Height));
        if (rect.IsEmpty) return;
        GpuReadback readback;
        using (var commands = device.BeginCommands())
        {
            readback = commands.ReadTexture(texture, rect);
            commands.Submit();
        }
        using (readback)
        {
            int rowBytes = rect.Width * 4;
            readback.CopyTo(destination, rowBytes);
            bool sourceBgra = texture.Format == GpuTextureFormat.Bgra8Unorm;
            if (sourceBgra != (format == PixelFormat.Bgra8888))
            {
                var data = destination.Slice(0, rowBytes * rect.Height);
                for (int i = 0; i + 3 < data.Length; i += 4) (data[i], data[i + 2]) = (data[i + 2], data[i]);
            }
        }
    }
}

/// <summary>渲染到 GPU 离屏纹理（RGBA8，预乘）的目标；<see cref="ReadPixels"/> 经 blit 回读。</summary>
public sealed class GpuOffscreenRenderTarget : GpuRenderTarget
{
    GpuTexture _texture;
    GpuTexture? _shiftScratch;
    double _scale;

    internal GpuOffscreenRenderTarget(GpuRenderBackend backend, PixelSize size, double scale) : base(backend)
    {
        if (size.IsEmpty) throw new ArgumentOutOfRangeException(nameof(size));
        _texture = Create(size);
        _scale = scale;
    }

    GpuTexture Create(PixelSize size) =>
        Backend.Device.CreateTexture(new GpuTextureDesc(size.Width, size.Height, GpuTextureFormat.Rgba8Unorm,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI offscreen target"));

    /// <summary>目标纹理（给合成器把它作为图层贴到其他目标上）。</summary>
    public GpuTexture Texture => _texture;

    /// <summary>离屏目标的逻辑子像素排列：窗口截图回读沿用窗口最近一帧的排列，测试用它检验双源混合 LCD 路径。</summary>
    internal LcdPixelGeometry LcdPixelGeometry { get; set; }

    public override PixelSize PixelSize => _texture.Size;
    public override double Scale => _scale;

    public override void Resize(PixelSize size, double scale)
    {
        if (size.IsEmpty) throw new ArgumentOutOfRangeException(nameof(size));
        ReleaseShiftScratch();
        _scale = scale;
        if (size == _texture.Size) return;
        _texture.Dispose();
        _texture = Create(size);
    }

    public override void Render(DisplayList content, in RenderOptions options)
    {
        var full = new PixelRect(0, 0, _texture.Width, _texture.Height);
        var area = options.Damage is { } d ? d.Intersect(full) : full;
        if (area.IsEmpty) return;
        bool shifted = CanUseScrollShift(content, options, full);
        Span<PixelRect> areas = stackalloc PixelRect[MaxAreas];
        int count = CollectAreas(options, full, shifted, areas);
        if (count == 0) (areas[0], count) = (full, 1);
        var commands = Backend.Device.BeginCommands();
        try
        {
            if (shifted) ShiftPixels(commands, options.Shift!.Value);
            var stats = Backend.RenderFrame(commands, content, _texture, _scale, areas[..count], options.ClearColor, options.VisualSlots,
                options.ClearColor.A >= 1f ? LcdPixelGeometry : LcdPixelGeometry.Unknown);
            Submit(commands, stats);
        }
        finally
        {
            commands.Dispose();
        }
    }

    // 目标自身保存上一帧；借助独立纹理避免同一资源上重叠复制
    void ShiftPixels(GpuCommandList commands, in FramebufferShift shift)
    {
        _shiftScratch ??= Backend.Device.CreateTexture(new GpuTextureDesc(_texture.Width, _texture.Height, _texture.Format,
            GpuTextureUsage.Sampled, "AwAUI scroll scratch"));
        var source = shift.Source;
        commands.CopyTexture(_texture, source, _shiftScratch, source.X, source.Y);
        commands.CopyTexture(_shiftScratch, source, _texture, source.X + shift.Dx, source.Y + shift.Dy);
    }

    void ReleaseShiftScratch()
    {
        _shiftScratch?.Dispose();
        _shiftScratch = null;
    }

    internal override void RenderScene(SceneFrame frame, in RenderOptions options)
    {
        var full = new PixelRect(0, 0, _texture.Width, _texture.Height);
        var area = options.Damage is { } d ? d.Intersect(full) : full;
        if (area.IsEmpty) return;
        var commands = Backend.Device.BeginCommands();
        try
        {
            var stats = Backend.RenderSceneFrame(commands, frame, _texture, area, options.ClearColor);
            Submit(commands, stats);
        }
        finally
        {
            commands.Dispose();
        }
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format) =>
        ReadBack(Backend.Device, _texture, rect, destination, format);

    public override void Dispose()
    {
        ReleaseShiftScratch();
        _texture.Dispose();
    }
}

internal union RenderedFrame(DisplayList, SceneFrame);

/// <summary>本帧如何更新窗口画面的常驻副本（见 <see cref="GpuSurfaceRenderTarget"/>）。</summary>
internal readonly ref struct SurfaceCopyUpdate
{
    /// <summary>常驻副本；为 null 时直接画进交换链图像。</summary>
    public GpuTexture? Texture { get; init; }

    /// <summary>只重画这些区域（互不相交）；为空时整帧重画。</summary>
    public ReadOnlySpan<PixelRect> Areas { get; init; }

    /// <summary>重画之前先平移副本里已有的像素（滚动）。</summary>
    public FramebufferShift? Shift { get; init; }

    /// <summary>副本上一次整帧重画的帧号，见 <see cref="Atlas.MaskAtlas.BeginFrame"/>。</summary>
    public long RetainSince { get; init; }
}

/// <summary>
/// 渲染到窗口交换链的目标。交换链图像每帧轮换且内容未定义，所以窗口的画面另存一份常驻副本：
/// 受损区域较小时（光标、悬停、加载动画、流式文字）只在副本里重画这些区域，再整块搬进交换链图像；
/// 受损区域接近整个窗口时副本没有收益，直接画进交换链图像。
/// <see cref="ReadPixels"/> 把最近一帧的内容重画到离屏纹理后回读（截图与测试用）。
/// </summary>
internal sealed class GpuSurfaceRenderTarget : GpuRenderTarget
{
    /// <summary>尺寸稳定这么多帧之后才建立副本：拖动窗口边缘时尺寸逐帧变化，为每个尺寸新建一张整窗纹理不划算。</summary>
    const int SteadyFrames = 3;

    /// <summary>出现过小范围重画之后的这么多帧里，整帧重画也画进副本：其后的小范围重画不必再为重建它多画一次整帧。</summary>
    const int CopyCreditFrames = 45;

    /// <summary>连续这么多帧直接画进交换链图像（例如全窗口视频）后释放副本。</summary>
    const int CopyIdleFrames = 240;

    /// <summary>画面不能分区域重画（见 <see cref="Frame.FrameRecorder.TextDependsOnWholeFrame"/>）时，这么多帧之后再尝试使用副本。</summary>
    const int CopyRetryFrames = 60;

    readonly GpuSwapchain _swapchain;
    readonly ISoftwareLcdTextSurface? _lcdSurface;
    LcdPixelGeometry _lastLcdGeometry;
    double _scale;
    RenderedFrame _lastFrame;
    Color _lastClear;
    VisualSlotTable? _lastVisualSlots;
    bool _rendering;
    bool _disposed;
    (PixelSize Size, double Scale)? _pendingResize;

    GpuTexture? _copy;
    bool _copyValid;
    long _copyFullFrame;
    int _copyCredit;
    int _copyIdle;
    int _copyRetry;
    int _steadyFrames;

    public GpuSurfaceRenderTarget(GpuRenderBackend backend, GpuSwapchain swapchain, double scale, ISoftwareLcdTextSurface? lcdSurface = null) : base(backend)
    {
        _swapchain = swapchain;
        _lcdSurface = lcdSurface;
        _scale = scale;
        backend.SurfaceCopiesReleased += ReleaseCopy;
    }

    public override PixelSize PixelSize => _swapchain.Size;
    public override double Scale => _scale;

    public override void Resize(PixelSize size, double scale)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuSurfaceRenderTarget));
        if (_rendering)
        {
            // 防御绕过 UIHost 直接触发或 Present 期间同步重入的 Resize：待本帧渲染/提交完成后再调整交换链尺寸，
            // 避免在命令列表仍引用当前后备缓冲时释放 RTV。
            _pendingResize = (size, scale);
            return;
        }
        ApplyResize(size, scale);
    }

    void ApplyResize(PixelSize size, double scale)
    {
        _pendingResize = null;
        _scale = scale;
        _copyValid = false;
        _copyCredit = 0;
        _steadyFrames = 0;
        // 先让交换链等待在途帧执行完，再释放它们读取的副本
        _swapchain.Resize(size);
        if (_copy is not null && _copy.Size != size) ReleaseCopy();
    }

    void ReleaseCopy()
    {
        _copyValid = false;
        _copy?.Dispose();
        _copy = null;
    }

    /// <summary>
    /// 决定本帧画进哪里。返回的 <see cref="SurfaceCopyUpdate.Texture"/> 为 null 表示直接画进交换链图像；
    /// <paramref name="areas"/> 提供本帧要重画的区域的存储。
    /// </summary>
    SurfaceCopyUpdate PlanCopy(DisplayList content, in RenderOptions options, PixelRect full, Span<PixelRect> areas)
    {
        if (full.IsEmpty || (Backend.Capabilities & BackendCapabilities.SurfaceDamage) == 0) return default;
        bool shifted = CanUseScrollShift(content, options, full);
        int count = CollectAreas(options, full, shifted, areas);
        long pixels = 0, fullPixels = (long)full.Width * full.Height;
        for (int i = 0; i < count; i++) pixels += (long)areas[i].Width * areas[i].Height;
        bool small = count > 0 && pixels <= fullPixels / 2;
        if (small) _copyCredit = CopyCreditFrames;
        if (_steadyFrames < SteadyFrames) _steadyFrames++;

        if (_copyValid && small)
        {
            return new SurfaceCopyUpdate
            {
                Texture = _copy,
                Areas = areas[..count],
                Shift = shifted ? options.Shift : null,
                RetainSince = _copyFullFrame,
            };
        }
        if (_copyRetry > 0)
        {
            _copyRetry--;
            return default;
        }
        // 交换链不支持直接纹理拷贝（例如开启 framebufferOnly 的 Metal CAMetalLayer）时，
        // 把整帧画进常驻副本再全屏 DrawTexture 会付出双倍整帧渲染通道与 3× 带宽；
        // 仅在真正的小范围重画时维护常驻副本，大面积更新或滚动帧直接画进交换链图像。
        if (!small && !_swapchain.SupportsCopy)
        {
            if (_copyCredit > 0) _copyCredit--;
            return default;
        }
        if (_copyCredit == 0 || (_copy is null && (!small || _steadyFrames < SteadyFrames))) return default;
        if (!small) _copyCredit--;
        _copy ??= Backend.Device.CreateTexture(new GpuTextureDesc(full.Width, full.Height, _swapchain.Format,
            GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI window contents"));
        return new SurfaceCopyUpdate { Texture = _copy };
    }

    /// <summary>见 <see cref="RenderTarget.LastFramePresented"/>：交换链没有给出可绘制纹理时这一帧被丢弃，返回 false。</summary>
    public override bool LastFramePresented => _presented;

    bool _presented = true;

    public override void Render(DisplayList content, in RenderOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuSurfaceRenderTarget));
        _lastFrame = content;
        _lastClear = options.ClearColor;
        _lastVisualSlots = options.VisualSlots;
        bool failed = false;
        GpuCommandList? commands = null;
        _rendering = true;
        try
        {
            var lcdGeometry = options.ClearColor.A >= 1f
                ? _lcdSurface?.LcdPixelGeometry ?? LcdPixelGeometry.Unknown
                : LcdPixelGeometry.Unknown;
            if (lcdGeometry != _lastLcdGeometry)
            {
                _lastLcdGeometry = lcdGeometry;
                _copyValid = false;
            }

            // PlanCopy 返回的常驻副本可能在交换链准备期间因 DeviceLost 被释放。
            int generation = Backend.DeviceGeneration;
            var swapSize = _swapchain.Size;
            Span<PixelRect> areas = stackalloc PixelRect[MaxAreas];
            var update = PlanCopy(content, options, new PixelRect(0, 0, swapSize.Width, swapSize.Height), areas);
            // 提交成功之前副本的内容不确定：丢帧或异常时下一帧从头画
            _copyValid = false;
            // 画进副本时读目标的绘制读的是副本，交换链图像只写
            bool needsFramebufferRead = update.Texture is null && (content.HasBackdrop || !Backend.Device.Capabilities.SupportsFramebufferFetch);
            _swapchain.PrepareForFrame(needsFramebufferRead);
            if (!Backend.IsCurrentGeneration(generation))
                throw new GpuException("GPU device resources were invalidated while preparing the surface.");
            if (!Backend.TryRenderSurfaceFrame(_swapchain, content, Scale, options.ClearColor, options.VisualSlots, out commands, out var stats,
                    out bool copyReusable, lcdGeometry, update))
            {
                _presented = false;
                return;
            }
            commands!.Present(_swapchain);
            Submit(commands, stats);
            _presented = true;
            if (copyReusable)
            {
                _copyValid = true;
                _copyIdle = 0;
                if (update.Areas.IsEmpty) _copyFullFrame = Backend.FrameNumber;
            }
            else
            {
                if (update.Texture is not null) _copyRetry = CopyRetryFrames;
                if (_copy is not null && ++_copyIdle > CopyIdleFrames) ReleaseCopy();
            }
        }
        catch
        {
            failed = true;
            _copyValid = false;
            throw;
        }
        finally
        {
            commands?.Dispose();
            _rendering = false;
            if (!failed && !_disposed && _pendingResize is { } pending)
                ApplyResize(pending.Size, pending.Scale);
            else if (failed)
                _pendingResize = null;
        }
    }

    internal override void RenderScene(SceneFrame frame, in RenderOptions options)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(GpuSurfaceRenderTarget));
        _copyValid = false;
        _lastFrame = frame;
        _lastClear = options.ClearColor;
        bool failed = false;
        GpuCommandList? commands = null;
        _rendering = true;
        try
        {
            int generation = Backend.DeviceGeneration;
            var texture = _swapchain.AcquireNextTexture();
            if (!Backend.IsCurrentGeneration(generation))
                throw new GpuException("GPU device resources were invalidated while acquiring the swapchain texture.");
            if (texture is null)
            {
                _presented = false;
                return;
            }
            commands = Backend.Device.BeginCommands();
            if (!Backend.IsCurrentGeneration(generation))
                throw new GpuException("GPU device resources were invalidated while acquiring a command list.");
            var stats = Backend.RenderSceneFrame(commands, frame, texture, new PixelRect(0, 0, texture.Width, texture.Height), options.ClearColor);
            commands.Present(_swapchain);
            Submit(commands, stats);
            _presented = true;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            commands?.Dispose();
            _rendering = false;
            if (!failed && !_disposed && _pendingResize is { } pending)
                ApplyResize(pending.Size, pending.Scale);
            else if (failed)
                _pendingResize = null;
        }
    }

    public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format)
    {
        var size = _swapchain.Size;
        if (_lastFrame.Value is null || size.IsEmpty) return;
        using var offscreen = (GpuOffscreenRenderTarget)Backend.CreateOffscreenTarget(size, _scale);
        offscreen.LcdPixelGeometry = _lastLcdGeometry;
        switch (_lastFrame)
        {
            case SceneFrame scene:
                offscreen.RenderScene(scene, new RenderOptions(_lastClear));
                break;
            case DisplayList list:
                offscreen.Render(list, new RenderOptions(_lastClear, visualSlots: _lastVisualSlots));
                break;
        }
        offscreen.ReadPixels(rect, destination, format);
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pendingResize = null;
        Backend.SurfaceCopiesReleased -= ReleaseCopy;
        _swapchain.Dispose();
        ReleaseCopy();
    }
}
