using System;
using System.Threading;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;

namespace AwAUI.UI;

/// <summary>
/// <see cref="GpuViewport"/> 挂载并完成首次布局后触发的就绪事件参数（design/33 D64–D65）。
/// 在软件渲染后端下也会触发（<see cref="Interop"/> 为 null），便于外部引擎自动切换到
/// <see cref="GpuSurface.PresentSoftwareFallback"/>。
/// </summary>
public sealed class GpuViewportReadyEventArgs
{
    public GpuViewportReadyEventArgs(
        GpuViewportElement element,
        GpuSurface surface,
        GpuInteropFeature? interop,
        PixelSize pixelSize)
    {
        Element = element ?? throw new ArgumentNullException(nameof(element));
        Surface = surface ?? throw new ArgumentNullException(nameof(surface));
        Interop = interop;
        PixelSize = pixelSize;
    }

    /// <summary>对应的保留元素实例（可调用 <see cref="GpuViewportElement.RequestRender"/>）。</summary>
    public GpuViewportElement Element { get; }

    /// <summary>当前绑定的外部 GPU 表面（外部传入或元素自动创建）。</summary>
    public GpuSurface Surface { get; }

    /// <summary>当前渲染后端提供的 GPU 互操作能力；软件渲染后端或无 GPU 互操作时为 null。</summary>
    public GpuInteropFeature? Interop { get; }

    /// <summary>首次布局后的内容盒物理像素尺寸（<c>Round(width * scale) × Round(height * scale)</c>）。</summary>
    public PixelSize PixelSize { get; }
}

/// <summary>
/// <see cref="GpuViewport.OnRenderTick"/> 帧渲染回调参数。
/// </summary>
public sealed class GpuViewportFrameEventArgs
{
    public GpuViewportFrameEventArgs(
        GpuSurface surface,
        PixelSize pixelSize,
        double scale,
        TimeSpan timestamp)
    {
        Surface = surface ?? throw new ArgumentNullException(nameof(surface));
        PixelSize = pixelSize;
        Scale = scale;
        Timestamp = timestamp;
    }

    /// <summary>当前绑定的外部 GPU 表面。</summary>
    public GpuSurface Surface { get; }

    /// <summary>当前布局内容盒的物理像素尺寸。</summary>
    public PixelSize PixelSize { get; }

    /// <summary>当前窗口或管线的 DPI 缩放比。</summary>
    public double Scale { get; }

    /// <summary>宿主帧时钟的单调时间戳。</summary>
    public TimeSpan Timestamp { get; }
}

/// <summary>
/// 零拷贝外部 3D / GPU 纹理视口声明式节点（标签 <c>gpu-viewport</c>，design/33 D64–D65）：
/// 作为标准替换元素参与 CSS 布局、<c>object-fit</c> / <c>object-position</c>、<c>border-radius</c> 裁剪、
/// 透明度、阴影与浮层叠层（无原生子窗口 Airspace 遮挡问题），并经 <see cref="DrawingContext.DrawGpuSurface"/>
/// 将外部 GPU 纹理（或软件降级位图）零拷贝合成进 UI 帧。
/// </summary>
public sealed class GpuViewport : ElementNode
{
    /// <summary>可选外部自管理 <see cref="GpuSurface"/>；为 null 时在挂载后自动创建内部表面并在卸载时释放。</summary>
    public GpuSurface? Surface { get; set; }

    /// <summary>CSS 未指定宽度时的固有逻辑宽度（逻辑像素）。</summary>
    public float? Width { get; set; }

    /// <summary>CSS 未指定高度时的固有逻辑高度（逻辑像素）。</summary>
    public float? Height { get; set; }

    /// <summary>外部纹理合成时的采样过滤方式（默认双线性 <see cref="ImageSampling.Linear"/>）。</summary>
    public ImageSampling Sampling { get; set; } = ImageSampling.Linear;

    /// <summary>
    /// 是否按宿主帧时钟（<see cref="UIHost"/>）每帧持续驱动 <see cref="OnRenderTick"/>。
    /// 为 false 且静止时零帧请求开销，可按需通过 <see cref="GpuViewportElement.RequestRender"/> 或外部线程
    /// <see cref="GpuSurface.Present"/> 触发重绘。
    /// </summary>
    public bool ContinuousRendering { get; set; }

    /// <summary>挂载并完成初始布局后触发，提供元素、表面、互操作能力（软件后端为 null）及初始物理像素尺寸。</summary>
    public Action<GpuViewportReadyEventArgs>? OnInteropReady { get; set; }

    /// <summary>布局内容盒物理像素尺寸（<c>Round(width * scale) × Round(height * scale)</c>）变化时去重回调。</summary>
    public Action<PixelSize>? OnViewportResize { get; set; }

    /// <summary>连续渲染或手动调用 <see cref="GpuViewportElement.RequestRender"/> 时由宿主帧节拍触发的渲染回调。</summary>
    public Action<GpuViewportFrameEventArgs>? OnRenderTick { get; set; }

    /// <summary>底层 <see cref="GpuInteropFeature.ContextLost"/> 触发时转发到 UI 线程的通知回调。</summary>
    public Action? OnContextLost { get; set; }

    /// <summary>
    /// 底层 <see cref="GpuInteropFeature.ResourcesInvalidated"/> 触发时转发到 UI 线程的通知回调：
    /// 此前导入的纹理已失效，互操作仍可用，应重新导入并 <see cref="GpuSurface.Present"/> 新帧。
    /// </summary>
    public Action? OnResourcesInvalidated { get; set; }

    protected internal override Element CreateElement() => new GpuViewportElement();

    protected internal override void Diff(ElementNode? oldNode, Element element)
    {
        base.Diff(oldNode, element);
        var old = (GpuViewport?)oldNode;
        var e = (GpuViewportElement)element;
        if (old is null || old.Width != Width || old.Height != Height) e.SetNaturalSize(Width ?? 0, Height ?? 0);
        if (old is null || old.Sampling != Sampling) e.SetSampling(Sampling);
        if (old is null || !ReferenceEquals(old.OnInteropReady, OnInteropReady)) e.SetInteropReadyCallback(OnInteropReady);
        if (old is null || !ReferenceEquals(old.OnViewportResize, OnViewportResize)) e.SetViewportResizeCallback(OnViewportResize);
        if (old is null || !ReferenceEquals(old.OnRenderTick, OnRenderTick)) e.SetRenderTickCallback(OnRenderTick);
        if (old is null || !ReferenceEquals(old.OnContextLost, OnContextLost)) e.SetContextLostCallback(OnContextLost);
        if (old is null || !ReferenceEquals(old.OnResourcesInvalidated, OnResourcesInvalidated)) e.SetResourcesInvalidatedCallback(OnResourcesInvalidated);
        if (old is null || !ReferenceEquals(old.Surface, Surface)) e.SetExternalSurface(Surface);
        if (old is null || old.ContinuousRendering != ContinuousRendering) e.SetContinuousRendering(ContinuousRendering);
    }
}

/// <summary>
/// <see cref="GpuViewport"/> 背后的保留元素（替换元素叶子，标签 <c>gpu-viewport</c>）。
/// 管理 <see cref="GpuSurface"/> 生命周期、跨线程 <see cref="GpuSurface.FramePresented"/> 标脏调度、
/// <see cref="GpuInteropFeature.ContextLost"/> 转发以及物理像素尺寸变化去重通知。
/// </summary>
public sealed class GpuViewportElement : ReplacedElement
{
    readonly GpuViewportContent _content = new();
    readonly Action _crossThreadPaintAction;
    readonly Action _crossThreadContextLostAction;
    readonly Action _crossThreadResourcesInvalidatedAction;
    readonly Action _crossThreadRequestRenderAction;

    UIRoot? _attachedRoot;
    GpuInteropFeature? _interop;
    GpuSurface? _externalSurface;
    GpuSurface? _ownedSurface;
    GpuSurface? _activeSurface;
    bool _continuousRendering;
    bool _renderRequested;
    bool _interopReadyNotified;
    PixelSize _lastPixelSize;
    int _crossThreadPaintQueued;

    Action<GpuViewportReadyEventArgs>? _onInteropReady;
    Action<PixelSize>? _onViewportResize;
    Action<GpuViewportFrameEventArgs>? _onRenderTick;
    Action? _onContextLost;
    Action? _onResourcesInvalidated;

    public GpuViewportElement() : base("gpu-viewport")
    {
        _content.Owner = this;
        _crossThreadPaintAction = ApplyCrossThreadFramePresented;
        _crossThreadContextLostAction = DispatchContextLostOnUiThread;
        _crossThreadResourcesInvalidatedAction = DispatchResourcesInvalidatedOnUiThread;
        _crossThreadRequestRenderAction = ApplyRequestRenderOnUiThread;
    }

    /// <summary>当前绑定的 <see cref="GpuSurface"/>；尚未挂载或已卸载时为 null。</summary>
    public GpuSurface? Surface => _activeSurface;

    /// <summary>当前挂载根的 GPU 互操作能力；软件渲染后端或未挂载时为 null。</summary>
    public GpuInteropFeature? Interop => _interop;

    /// <summary>当前采样过滤方式。</summary>
    public ImageSampling Sampling => _content.Sampling;

    /// <summary>是否处于宿主帧时钟连续渲染模式。</summary>
    public bool ContinuousRendering => _continuousRendering;

    /// <summary>最近一次布局计算得到的内容盒物理像素尺寸。</summary>
    public PixelSize PixelSize => _lastPixelSize;

    internal bool NeedsTick => _continuousRendering || _renderRequested;

    /// <summary>
    /// 手动请求下一帧重绘（并触发一次 <see cref="GpuViewport.OnRenderTick"/>）。
    /// 线程安全：从非 UI 线程调用时自动经 <see cref="UIRoot.Dispatcher"/> 投递到 UI 线程执行。
    /// </summary>
    public void RequestRender()
    {
        var root = Volatile.Read(ref _attachedRoot);
        if (root is null) return;
        var dispatcher = root.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            ApplyRequestRenderOnUiThread();
            return;
        }
        dispatcher.Post(_crossThreadRequestRenderAction);
    }

    void ApplyRequestRenderOnUiThread()
    {
        var root = Root;
        if (root is null) return;
        _renderRequested = true;
        MarkDirty(ElementDirtyFlags.Paint);
        root.RequestFrame();
    }

    internal void SetNaturalSize(float width, float height)
    {
        var size = new Size(Clean(width), Clean(height));
        if (_content.Size.Equals(size)) return;
        _content.Size = size;
        PropertyChanged("size", ElementDirtyFlags.Layout | ElementDirtyFlags.Paint);
    }

    internal void SetSampling(ImageSampling sampling)
    {
        if (sampling != ImageSampling.Nearest) sampling = ImageSampling.Linear;
        if (_content.Sampling == sampling) return;
        _content.Sampling = sampling;
        _content.PaintedDrawOp = false;
        PropertyChanged("sampling", ElementDirtyFlags.Paint);
    }

    internal void SetContinuousRendering(bool continuous)
    {
        if (_continuousRendering == continuous) return;
        _continuousRendering = continuous;
        if (continuous) Root?.RequestFrame();
    }

    internal void SetExternalSurface(GpuSurface? surface)
    {
        if (ReferenceEquals(_externalSurface, surface)) return;
        _externalSurface = surface;
        if (Root is not null)
        {
            RebindActiveSurface();
            PropertyChanged("surface", ElementDirtyFlags.Paint);
        }
    }

    internal void SetInteropReadyCallback(Action<GpuViewportReadyEventArgs>? callback)
    {
        if (ReferenceEquals(_onInteropReady, callback)) return;
        bool wasNull = _onInteropReady is null;
        _onInteropReady = callback;
        if (wasNull && callback is not null && _interopReadyNotified && Root is not null && _activeSurface is { } surface)
        {
            callback(new GpuViewportReadyEventArgs(this, surface, _interop, _lastPixelSize));
        }
    }

    internal void SetViewportResizeCallback(Action<PixelSize>? callback) => _onViewportResize = callback;

    internal void SetRenderTickCallback(Action<GpuViewportFrameEventArgs>? callback) => _onRenderTick = callback;

    internal void SetContextLostCallback(Action? callback) => _onContextLost = callback;

    internal void SetResourcesInvalidatedCallback(Action? callback) => _onResourcesInvalidated = callback;

    internal override void OnRootChanged(UIRoot? oldRoot, UIRoot? newRoot)
    {
        if (oldRoot is not null)
        {
            DetachFromRoot(oldRoot);
        }

        if (newRoot is not null)
        {
            Volatile.Write(ref _attachedRoot, newRoot);
            _interopReadyNotified = false;
            _lastPixelSize = default;
            _renderRequested = false;
            Volatile.Write(ref _crossThreadPaintQueued, 0);

            newRoot.RegisterGpuViewport(this);
            AttachInterop(newRoot.GpuInterop);
            RebindActiveSurface();
            newRoot.LayoutCompleted += OnRootLayoutCompleted;

            if (_continuousRendering) newRoot.RequestFrame();
        }
    }

    internal override void ReleaseContent()
    {
        var root = Volatile.Read(ref _attachedRoot);
        if (root is not null)
        {
            DetachFromRoot(root);
        }
        else
        {
            DetachInterop();
            DetachActiveSurface();
        }
    }

    void DetachFromRoot(UIRoot root)
    {
        Volatile.Write(ref _attachedRoot, null);
        root.LayoutCompleted -= OnRootLayoutCompleted;
        root.UnregisterGpuViewport(this);
        DetachInterop();
        DetachActiveSurface();
        _interopReadyNotified = false;
        _lastPixelSize = default;
        _renderRequested = false;
        Volatile.Write(ref _crossThreadPaintQueued, 0);
    }

    void AttachInterop(GpuInteropFeature? interop)
    {
        DetachInterop();
        _interop = interop;
        if (interop is not null)
        {
            interop.ContextLost += OnInteropContextLost;
            interop.ResourcesInvalidated += OnInteropResourcesInvalidated;
        }
    }

    void DetachInterop()
    {
        var interop = _interop;
        if (interop is null) return;
        _interop = null;
        interop.ContextLost -= OnInteropContextLost;
        interop.ResourcesInvalidated -= OnInteropResourcesInvalidated;
    }

    void RebindActiveSurface()
    {
        DetachActiveSurface();
        GpuSurface active;
        if (_externalSurface is not null)
        {
            active = _externalSurface;
        }
        else
        {
            _ownedSurface = _interop?.CreateSurface() ?? new GpuSurface();
            active = _ownedSurface;
        }
        _activeSurface = active;
        _content.Surface = active;
        active.FramePresented += OnSurfaceFramePresented;
    }

    void DetachActiveSurface()
    {
        var active = _activeSurface;
        _activeSurface = null;
        _content.Surface = null;
        _content.PaintedDrawOp = false;
        _content.LastPaintedSurface = null;
        _content.LastPaintedSize = default;
        if (active is not null)
            active.FramePresented -= OnSurfaceFramePresented;
        var owned = _ownedSurface;
        _ownedSurface = null;
        owned?.Dispose();
    }

    void OnSurfaceFramePresented()
    {
        var root = Volatile.Read(ref _attachedRoot);
        if (root is null) return;
        var dispatcher = root.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            if (!ReferenceEquals(Root, root)) return;
            MarkSurfacePresentedOnUiThread(root);
            return;
        }

        // 合并高频外部 3D 渲染线程的标脏投递，避免向 UI 队列堆积重复委托
        if (Interlocked.Exchange(ref _crossThreadPaintQueued, 1) == 0)
        {
            dispatcher.Post(_crossThreadPaintAction);
        }
    }

    void ApplyCrossThreadFramePresented()
    {
        Interlocked.Exchange(ref _crossThreadPaintQueued, 0);
        var root = Root;
        if (root is null) return;
        MarkSurfacePresentedOnUiThread(root);
    }

    /// <summary>
    /// 零重录快路径：当当前 <see cref="GpuSurface"/> 已在上一帧录制为 <c>DrawGpuSurface</c> 且像素尺寸未变时，
    /// 外部 3D 引擎翻帧不改变任何 DisplayList 命令（后端在渲染期动态调用 <see cref="GpuSurface.AcquireLatestFrame"/>），
    /// 只需通知 <see cref="UIHost"/> 跳过 UI 重录、仅重提交并局部刷新本视口区域即可。
    /// </summary>
    void MarkSurfacePresentedOnUiThread(UIRoot root)
    {
        var surface = _activeSurface;
        if (root.Host is not null
            && _content.PaintedDrawOp
            && ReferenceEquals(_content.LastPaintedSurface, surface)
            && surface is { IsDisposed: false }
            && surface.AcquireLatestFrame() is not null
            && surface.Size == _content.LastPaintedSize)
        {
            root.MarkGpuSurfacePresentDirty(this);
            root.RequestFrame();
            return;
        }
        _content.PaintedDrawOp = false;
        MarkDirty(ElementDirtyFlags.Paint);
        root.RequestFrame();
    }

    void OnInteropContextLost()
    {
        var root = Volatile.Read(ref _attachedRoot);
        if (root is null) return;
        var dispatcher = root.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            DispatchContextLostOnUiThread();
            return;
        }
        dispatcher.Post(_crossThreadContextLostAction);
    }

    void DispatchContextLostOnUiThread()
    {
        var root = Root;
        if (root is null) return;
        MarkDirty(ElementDirtyFlags.Paint);
        root.RequestFrame();
        _onContextLost?.Invoke();
    }

    void OnInteropResourcesInvalidated()
    {
        var root = Volatile.Read(ref _attachedRoot);
        if (root is null) return;
        var dispatcher = root.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            DispatchResourcesInvalidatedOnUiThread();
            return;
        }
        dispatcher.Post(_crossThreadResourcesInvalidatedAction);
    }

    void DispatchResourcesInvalidatedOnUiThread()
    {
        var root = Root;
        if (root is null) return;
        // 失效的帧不再绘制；按需渲染模式也补一次渲染节拍，使用方可在 OnRenderTick 中重新导入。
        _renderRequested = true;
        MarkDirty(ElementDirtyFlags.Paint);
        root.RequestFrame();
        _onResourcesInvalidated?.Invoke();
    }

    void OnRootLayoutCompleted(UIRoot root)
    {
        if (!ReferenceEquals(Root, root)) return;
        var pixelSize = ComputeCurrentPixelSize(out _);

        if (!_interopReadyNotified)
        {
            _interopReadyNotified = true;
            _lastPixelSize = pixelSize;
            var surface = _activeSurface;
            if (surface is not null)
                _onInteropReady?.Invoke(new GpuViewportReadyEventArgs(this, surface, _interop, pixelSize));
            return;
        }

        if (pixelSize != _lastPixelSize)
        {
            _lastPixelSize = pixelSize;
            _onViewportResize?.Invoke(pixelSize);
        }
    }

    internal void TickRender(TimeSpan timestamp)
    {
        bool shouldTick = _continuousRendering || _renderRequested;
        _renderRequested = false;
        if (!shouldTick) return;
        var root = Root;
        var surface = _activeSurface;
        var callback = _onRenderTick;
        if (root is null || surface is null || surface.IsDisposed || callback is null) return;
        var pixelSize = ComputeCurrentPixelSize(out double scale);
        callback(new GpuViewportFrameEventArgs(surface, pixelSize, scale, timestamp));
    }

    internal PixelSize ComputeCurrentPixelSize(out double scale)
    {
        var root = Root;
        scale = root?.Host is { } host
            ? host.EffectiveRenderScale
            : (root?.Pipeline is RenderPipeline rp ? rp.Scale : 1.0);
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1.0;

        var box = Render;
        if (box is not { HasBox: true } || !box.Geometry.Valid)
            return default;

        double w = box.Geometry.ContentWidth;
        double h = box.Geometry.ContentHeight;
        if (!(w > 0) || !(h > 0) || double.IsNaN(w) || double.IsNaN(h) || double.IsInfinity(w) || double.IsInfinity(h))
            return default;

        int pw = Math.Max(0, (int)Math.Round(w * scale, MidpointRounding.AwayFromZero));
        int ph = Math.Max(0, (int)Math.Round(h * scale, MidpointRounding.AwayFromZero));
        return new PixelSize(pw, ph);
    }

    static float Clean(float value) =>
        value > 0 && !float.IsNaN(value) && !float.IsInfinity(value) ? Math.Min(value, 1e7f) : 0;

    internal override ReplacedContent? GetContent(RenderPipeline pipeline) => _content;

    sealed class GpuViewportContent : ReplacedContent
    {
        public GpuViewportElement? Owner;
        public GpuSurface? Surface;
        public ImageSampling Sampling = ImageSampling.Linear;
        public Size Size;
        public GpuSurface? LastPaintedSurface;
        public PixelSize LastPaintedSize;
        public bool PaintedDrawOp;

        public override Size NaturalSize => Size;

        public override void Paint(DrawingContext dc, Rect contentBox, ComputedStyle style, float scale)
        {
            var surface = Surface;
            if (surface is null || surface.IsDisposed || surface.AcquireLatestFrame() is null)
            {
                PaintedDrawOp = false;
                LastPaintedSurface = null;
                LastPaintedSize = default;
                return;
            }
            if (!(contentBox.Width > 0) || !(contentBox.Height > 0))
            {
                PaintedDrawOp = false;
                return;
            }

            float safeScale = scale > 0 && !float.IsInfinity(scale) && !float.IsNaN(scale) ? scale : 1f;
            var pxSize = surface.Size;
            var natural = !pxSize.IsEmpty
                ? new Size(pxSize.Width / safeScale, pxSize.Height / safeScale)
                : Size;

            var dst = ObjectFitting.Place(style.ObjectFit, style.ObjectPosition, natural, naturalRatio: null, contentBox);
            if (!(dst.Width > 0) || !(dst.Height > 0))
            {
                PaintedDrawOp = false;
                return;
            }
            dst = ObjectFitting.SnapToDevice(dst, safeScale);

            bool clipped = BeginContentClip(dc, contentBox, style, Owner, Overflows(dst, contentBox));
            try
            {
                dc.DrawGpuSurface(surface, dst, Sampling, opacity: 1f);
                LastPaintedSurface = surface;
                LastPaintedSize = pxSize;
                PaintedDrawOp = true;
            }
            finally
            {
                if (clipped) dc.Restore();
            }
        }
    }
}
