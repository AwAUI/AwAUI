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

    /// <summary>最近一帧的统计；<see cref="GpuFrameStats.GpuTime"/> 在 <see cref="WaitForGpu"/> 之后才有值。</summary>
    public GpuFrameStats? LastFrameStats { get; private protected set; }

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
        if (LastFrameStats is not null) LastFrameStats.GpuTime = LastSubmission.GpuTime;
    }

    private protected void Submit(GpuCommandList commands, GpuFrameStats stats)
    {
        try
        {
            LastSubmission = commands.Submit();
            Backend.NotifySubmitted();
            LastFrameStats = stats;
        }
        catch
        {
            Backend.ClearPendingConsumedFrames();
            throw;
        }
        Backend.NotifyPendingConsumedFrames();
    }

    // 交换链后备缓冲不保留上一帧。第一次滚动建立快照；中断、场景切换和尺寸变化时失效。
    GpuTexture? _history;
    bool _validHistory;
    private protected void InvalidateScrollHistory(bool release = false)
    {
        _validHistory = false;
        if (!release) return;
        _history?.Dispose();
        _history = null;
    }

    private protected bool CanUseScrollShift(DisplayList content, in RenderOptions options, PixelRect full)
    {
        if (options.Shift is not { IsEmpty: false } shift || options.Damage is null || content.HasBackdrop
            || (Backend.Capabilities & BackendCapabilities.ScrollShift) == 0
            || options.DamageRects is not { Count: > 0 and <= 4 } rects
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

    private protected GpuFrameStats DrawFrame(GpuCommandList commands, DisplayList content, GpuTexture texture,
        in RenderOptions options, bool surface, LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown)
    {
        var full = new PixelRect(0, 0, texture.Width, texture.Height);
        bool valid = _validHistory;
        _validHistory = false;
        if (!CanUseScrollShift(content, options, full))
        {
            // 传入位移但无法搬移时，仅重绘 damage 会留下旧像素。
            var area = !surface && options.Shift is null && options.Damage is { } damage ? damage.Intersect(full) : full;
            return Backend.RenderFrame(commands, content, texture, Scale, area, options.ClearColor, options.VisualSlots, lcdGeometry: lcdGeometry);
        }
        var shift = options.Shift!.Value;
        var rects = options.DamageRects!;

        if (_history is null || _history.Size != texture.Size || _history.Format != texture.Format)
        {
            InvalidateScrollHistory(release: true);
            _history = Backend.Device.CreateTexture(new GpuTextureDesc(full.Width, full.Height, texture.Format,
                GpuTextureUsage.Sampled, "AwAUI scroll history"));
            valid = false;
        }
        GpuFrameStats stats;
        if (surface && !valid)
            stats = Backend.RenderFrame(commands, content, texture, Scale, full, options.ClearColor, options.VisualSlots, lcdGeometry: lcdGeometry);
        else
        {
            // 离屏目标自身保存上帧；借助独立纹理避免同一资源上重叠复制。
            if (surface) commands.CopyTexture(_history, full, texture, 0, 0);
            else commands.CopyTexture(texture, shift.Source, _history, shift.Source.X, shift.Source.Y);
            commands.CopyTexture(_history, shift.Source, texture, shift.Source.X + shift.Dx, shift.Source.Y + shift.Dy);
            stats = Backend.RenderFrame(commands, content, texture, Scale, rects[0], options.ClearColor, options.VisualSlots, lcdGeometry: lcdGeometry);
            for (int i = 1; i < rects.Count; i++)
            {
                var more = Backend.RenderFrame(commands, content, texture, Scale, rects[i], options.ClearColor, options.VisualSlots, append: true, lcdGeometry: lcdGeometry);
                stats.RecordTime += more.RecordTime;
                stats.EncodeTime += more.EncodeTime;
                stats.Instances += more.Instances;
                stats.Layers += more.Layers;
                stats.DrawCalls += more.DrawCalls;
                stats.RenderPasses += more.RenderPasses;
                stats.DstCopies += more.DstCopies;
                stats.UploadBytes += more.UploadBytes;
                stats.PathMasksRasterized += more.PathMasksRasterized;
                stats.GlyphsRasterized += more.GlyphsRasterized;
            }
        }
        if (surface)
        {
            commands.CopyTexture(texture, full, _history, 0, 0);
            _validHistory = true;
        }
        return stats;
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
        InvalidateScrollHistory(release: true);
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
        var commands = Backend.Device.BeginCommands();
        try
        {
            var stats = DrawFrame(commands, content, _texture, options, surface: false, lcdGeometry: options.ClearColor.A >= 1f ? LcdPixelGeometry : LcdPixelGeometry.Unknown);
            Submit(commands, stats);
        }
        catch
        {
            InvalidateScrollHistory();
            throw;
        }
        finally
        {
            commands.Dispose();
        }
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
        catch
        {
            InvalidateScrollHistory();
            throw;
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
        InvalidateScrollHistory(release: true);
        _texture.Dispose();
    }
}

internal union RenderedFrame(DisplayList, SceneFrame);

/// <summary>
/// 渲染到窗口交换链的目标。交换链图像每帧轮换且内容未定义，因此受损区域被忽略、总是整帧重画。
/// <see cref="ReadPixels"/> 把最近一帧的内容重画到离屏纹理后回读（截图与测试用）。
/// </summary>
internal sealed class GpuSurfaceRenderTarget : GpuRenderTarget
{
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

    public GpuSurfaceRenderTarget(GpuRenderBackend backend, GpuSwapchain swapchain, double scale, ISoftwareLcdTextSurface? lcdSurface = null) : base(backend)
    {
        _swapchain = swapchain;
        _lcdSurface = lcdSurface;
        _scale = scale;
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
        InvalidateScrollHistory(release: false);
        _swapchain.Resize(size);
        InvalidateScrollHistory(release: true);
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
                InvalidateScrollHistory();
            }

            var swapSize = _swapchain.Size;
            bool needsFramebufferRead = content.HasBackdrop || !Backend.Device.Capabilities.SupportsFramebufferFetch;
            _swapchain.PrepareForFrame(needsFramebufferRead);
            if (!swapSize.IsEmpty && !CanUseScrollShift(content, options, new PixelRect(0, 0, swapSize.Width, swapSize.Height)))
            {
                InvalidateScrollHistory();
                if (!Backend.TryRenderSurfaceFrame(_swapchain, content, Scale, options.ClearColor, options.VisualSlots, out commands, out var deferredStats, lcdGeometry: lcdGeometry))
                {
                    _presented = false;
                    return;
                }
                commands!.Present(_swapchain);
                Submit(commands, deferredStats);
                _presented = true;
                return;
            }

            var texture = _swapchain.AcquireNextTexture();
            if (texture is null)
            {
                // 取不到可绘制纹理（窗口不可见或超时）：丢帧，由调用方在下一次机会重画
                InvalidateScrollHistory();
                _presented = false;
                return;
            }
            commands = Backend.Device.BeginCommands();
            var stats = DrawFrame(commands, content, texture, options, surface: true, lcdGeometry: lcdGeometry);
            commands.Present(_swapchain);
            Submit(commands, stats);
            _presented = true;
        }
        catch
        {
            failed = true;
            InvalidateScrollHistory();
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
        InvalidateScrollHistory();
        _lastFrame = frame;
        _lastClear = options.ClearColor;
        bool failed = false;
        GpuCommandList? commands = null;
        _rendering = true;
        try
        {
            var texture = _swapchain.AcquireNextTexture();
            if (texture is null)
            {
                InvalidateScrollHistory();
                _presented = false;
                return;
            }
            commands = Backend.Device.BeginCommands();
            var stats = Backend.RenderSceneFrame(commands, frame, texture, new PixelRect(0, 0, texture.Width, texture.Height), options.ClearColor);
            commands.Present(_swapchain);
            Submit(commands, stats);
            _presented = true;
        }
        catch
        {
            failed = true;
            InvalidateScrollHistory();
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
        InvalidateScrollHistory(release: false);
        _swapchain.Dispose();
        InvalidateScrollHistory(release: true);
    }
}
