using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using AwAUI.Graphics.Interop;
using AwAUI.Platform;
using AwAUI.Text;
using AwAUI.Threading;
using AwAUI.UI.Accessibility;
using AwAUI.UI.HotReload;

namespace AwAUI.UI;

/// <summary>
/// 帧管线中 Build 之后的阶段（样式级联、布局、绘制、提交）的接入点。集成阶段实现它并设置到 <see cref="UIRoot.Pipeline"/>。
/// </summary>
public abstract class FramePipeline
{
    /// <summary>在每帧的 Build 阶段之后执行；应处理并清除元素上的脏标记。</summary>
    public abstract void Run(UIRoot root);

    /// <summary>
    /// 根登记了一张组件样式表（某个组件类型首次挂载，见 <see cref="Component.ScopedStyleSheet"/>）。在 Build 阶段同步调用；
    /// 管线应把它加入级联（Author 来源）。挂接到根之前登记的样式表见 <see cref="UIRoot.ComponentStyleSheets"/>。
    /// </summary>
    public virtual void OnComponentStyleSheet(UIRoot root, ComponentStyleSheet sheet) { }

    /// <summary>
    /// 热重载替换或移除了一张已登记的组件样式表。<paramref name="replacement"/> 为 null 表示移除；
    /// 管线应原位替换级联中的样式表，保持它在其他组件样式表之间的顺序。
    /// </summary>
    public virtual void OnComponentStyleSheetUpdated(UIRoot root, ComponentStyleSheet previous, ComponentStyleSheet? replacement) { }
}

/// <summary>组件类型带来的一张样式表（<see cref="Component.ScopedStyleSheet"/> 或 <see cref="Component.GlobalStyleSheet"/>）。</summary>
public sealed class ComponentStyleSheet
{
    internal ComponentStyleSheet(Type componentType, string text, bool isGlobal)
    {
        ComponentType = componentType;
        Text = text;
        IsGlobal = isGlobal;
    }

    /// <summary>首次带来它的组件类型。</summary>
    public Type ComponentType { get; }

    /// <summary>CSS 文本。</summary>
    public string Text { get; }

    /// <summary>是否为全局样式（否则为作用域样式）。</summary>
    public bool IsGlobal { get; }

    /// <summary>样式表的来源名（诊断与 DevTools 显示）：组件类型全名，全局样式加 <c> (global)</c>。</summary>
    public string SourceName => (ComponentType.FullName ?? ComponentType.Name) + (IsGlobal ? " (global)" : "");

    public override string ToString() => SourceName;
}

/// <summary>
/// UI 根：把根组件挂到 <see cref="RootElement"/> 下，维护脏组件集合，并按需执行帧的 Build 阶段
/// （design/05「帧内流程」：Input → Animate → Build → Style → Layout → Paint → Commit）。
/// <para>
/// 平台的帧时钟订阅 <see cref="FrameRequested"/>（或轮询 <see cref="NeedsFrame"/>），在下一个垂直同步时调用 <see cref="RunFrame"/>。
/// 一帧内脏组件按深度自上而下重建，每个组件最多一次；Build 期间又被弄脏的组件推迟到下一帧，
/// 连续 <see cref="MaxReentrantFrames"/> 帧都如此时视为循环重建（AW1005）并停止重建它们。
/// </para>
/// <para>只能在构造它的 UI 线程上使用；若给定调度器，构造时把它登记为本线程的响应式调度器，跨线程的 State 写入经它封送。</para>
/// </summary>
public sealed class UIRoot
{
    /// <summary>连续多少帧出现「Build 中弄脏已重建的组件」后判定为循环重建。</summary>
    public const int MaxReentrantFrames = 50;

    readonly IDispatcher? _dispatcher;
    readonly Fiber _rootFiber;
    readonly Reconciler _reconciler;
    List<Component> _dirty = new();
    List<Component> _dirtySpare = new();
    List<ElementBindingObserver> _dirtyBindings = new();
    List<ElementBindingObserver> _dirtyBindingsSpare = new();
    List<VisualBindingObserver> _dirtyVisualBindings = new();
    List<VisualBindingObserver> _dirtyVisualBindingsSpare = new();
    List<Element> _dirtyComposite = new();
    List<Element> _dirtyCompositeSpare = new();
    List<Element> _dirtyLiveText = new();
    List<Element> _dirtyLiveTextSpare = new();
    readonly List<Component> _deferred = new();
    readonly List<Component> _commit = new();
    readonly List<ElementTreeObserver> _observers = new();
    readonly List<UIError> _unhandled = new();

    Node? _pendingRoot;
    bool _rootDirty;
    bool _inFrame;
    bool _inPipeline;
    bool _frameRequested;
    int _reentrantFrames;
    int _dispatchDepth;
    long _queueSeq;

    public UIRoot(IDispatcher? dispatcher = null)
    {
        _dispatcher = dispatcher;
        if (dispatcher is not null && dispatcher.CheckAccess()) Reactive.CurrentThreadDispatcher = dispatcher;
        RootElement = new Element("root");
        RootElement._root = this;
        _rootFiber = new Fiber { Kind = FiberKind.Root, Element = RootElement };
        _reconciler = new Reconciler(this);
        FocusManager = new FocusManager(this);
        Input = new InputManager(this);
        Selection = new TextSelection(this);
        DragDrop = new DragDropManager(this);
        Overlay = new OverlayRoot(this);
        if (HotReloadFeature.IsEnabled) HotReloadManager.Attach(this);
    }

    /// <summary>DevTools 挂载时启用失效来源（<c>InvalidatedBy</c>）跟踪；未挂载时跳过来源记录并允许脏传播提前终止。</summary>
    internal bool TrackInvalidation;

    /// <summary>树中带有正 TabIndex（&gt; 0）的已挂载元素计数；为 0 时 <see cref="FocusManager.MoveFocus"/> 走零分配前序增量步进。</summary>
    internal int PositiveTabIndexCount;

    /// <summary>已挂载的 <see cref="IServiceProviderBoundary"/> 计数；为 0 时 <c>@inject</c>/<c>[Inject]</c> 完全跳过祖先链遍历。</summary>
    internal int _serviceBoundaryCount;

    /// <summary>已挂载的 <see cref="ContextProvider{T}"/> 计数；为 0 时 <c>@inject</c>/<c>[Inject]</c> 完全跳过上下文回落遍历。</summary>
    internal int _contextProviderCount;

    /// <summary>构造时给定的 UI 线程调度器（异步图片解码据此回到 UI 线程）。</summary>
    internal IDispatcher? Dispatcher => _dispatcher;

    /// <summary>承载这个根的 <see cref="UIHost"/>；无窗口渲染（测试、服务端）直接构造 <see cref="UIRoot"/> 时为 null。</summary>
    public UIHost? Host { get; internal set; }

    /// <summary>无窗口宿主时的自定义帧快照回调（供无头测试或自定义渲染集成注入）。</summary>
    public Func<float?, Graphics.Bitmap?>? SnapshotProvider { get; set; }

    /// <summary>无窗口宿主时的自定义单元素位图快照回调（供无头测试或自定义渲染集成注入）。</summary>
    public Func<Element, float?, Graphics.Bitmap?>? ElementSnapshotProvider { get; set; }

    /// <summary>无窗口宿主时的自定义单元素隔离子树位图快照回调。</summary>
    public Func<Element, float?, Color?, IReadOnlySet<Element>?, Graphics.Bitmap?>? SubtreeSnapshotProvider { get; set; }

    /// <summary>捕获当前已呈现帧的位图快照；调用方负责释放返回的 <see cref="Graphics.Bitmap"/>。</summary>
    public Graphics.Bitmap? CaptureSnapshot(float? scale = null)
        => Host is { } host ? host.CaptureSnapshot(scale) : SnapshotProvider?.Invoke(scale);

    /// <summary>捕获指定元素在当前已呈现帧中区域的位图快照；调用方负责释放返回的 <see cref="Graphics.Bitmap"/>。</summary>
    public Graphics.Bitmap? CaptureElementSnapshot(Element element, float? scale = null)
    {
        if (element is null) return null;
        if (Host is { } host) return host.CaptureElementSnapshot(element, scale);
        return ElementSnapshotProvider?.Invoke(element, scale);
    }

    /// <summary>将指定元素子树隔离渲染为位图快照（默认透明底，可跳过指定子元素）；调用方负责释放返回的 <see cref="Graphics.Bitmap"/>。</summary>
    public Graphics.Bitmap? CaptureSubtreeSnapshot(Element element, float? scale = null, Color? clear = null, IReadOnlySet<Element>? exclude = null)
    {
        if (element is null) return null;
        if (Host is { } host) return host.CaptureSubtreeSnapshot(element, scale, clear, exclude);
        return SubtreeSnapshotProvider?.Invoke(element, scale, clear, exclude);
    }

    /// <summary>
    /// 渲染后端提供的零拷贝外部 GPU 纹理互操作能力（经 <see cref="UIHost"/> 从
    /// <see cref="Graphics.RenderBackend.GetFeature{T}"/> 自动注入）；软件渲染后端或未配置时为 null。
    /// </summary>
    public GpuInteropFeature? GpuInterop { get; internal set; }

    UIClock? _clock;
    bool _clockSet;
    MotionEngine? _motion;
    ImageCache? _images;
    AccessibilityTree? _accessibility;
    List<NativeViewHostElement>? _nativeViewHosts;
    List<GpuViewportElement>? _gpuViewports;
    List<GpuViewportElement>? _dirtyGpuSurfacePresent;

    internal IReadOnlyList<NativeViewHostElement>? NativeViewHostsOrNull => _nativeViewHosts;

    internal void RegisterNativeViewHost(NativeViewHostElement host)
    {
        var list = _nativeViewHosts ??= new List<NativeViewHostElement>();
        if (!list.Contains(host)) list.Add(host);
    }

    internal void UnregisterNativeViewHost(NativeViewHostElement host)
    {
        _nativeViewHosts?.Remove(host);
    }

    internal IReadOnlyList<GpuViewportElement>? GpuViewportsOrNull => _gpuViewports;

    internal void RegisterGpuViewport(GpuViewportElement viewport)
    {
        var list = _gpuViewports ??= new List<GpuViewportElement>();
        if (!list.Contains(viewport)) list.Add(viewport);
    }

    internal void UnregisterGpuViewport(GpuViewportElement viewport)
    {
        _gpuViewports?.Remove(viewport);
        _dirtyGpuSurfacePresent?.Remove(viewport);
    }

    internal void MarkGpuSurfacePresentDirty(GpuViewportElement viewport)
    {
        var list = _dirtyGpuSurfacePresent ??= new List<GpuViewportElement>(2);
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], viewport)) return;
        list.Add(viewport);
    }

    internal bool ConsumeGpuSurfacePresentDirty(RenderPipeline pipeline, out Rect damage)
    {
        var list = _dirtyGpuSurfacePresent;
        if (list is null || list.Count == 0)
        {
            damage = default;
            return false;
        }
        Rect union = default;
        bool hasAny = false;
        for (int i = 0; i < list.Count; i++)
        {
            var r = pipeline.GetTransformedBounds(list[i]);
            if (r.Width <= 0 || r.Height <= 0) continue;
            if (!hasAny)
            {
                union = r;
                hasAny = true;
            }
            else
            {
                float x0 = MathF.Min(union.Left, r.Left);
                float y0 = MathF.Min(union.Top, r.Top);
                float x1 = MathF.Max(union.Right, r.Right);
                float y1 = MathF.Max(union.Bottom, r.Bottom);
                union = Rect.FromLTRB(x0, y0, x1, y1);
            }
        }
        list.Clear();
        damage = union;
        return true;
    }

    internal bool HasPendingGpuViewportFrames
    {
        get
        {
            var list = _gpuViewports;
            if (list is null || list.Count == 0) return false;
            for (int i = 0; i < list.Count; i++)
                if (list[i].NeedsTick) return true;
            return false;
        }
    }

    /// <summary>
    /// UI 线程的时间源与定时器（动画图片按帧时长推进）。默认：有调度器时为系统时钟（<see cref="UIClock.ScheduleFrame"/> 与窗口帧对齐），否则为 null（动画停在第一帧）。
    /// 测试与确定性的无窗口渲染可设置 <see cref="ManualUIClock"/>。
    /// </summary>
    public UIClock? Clock
    {
        get
        {
            if (!_clockSet)
            {
                _clockSet = true;
                if (Host?.Window.GetFeature<IPlatformClock>() is { } platformClock)
                    _clock = new FrameUIClock(this, UIClock.FromPlatform(platformClock));
                else if (_dispatcher is not null)
                    _clock = new FrameUIClock(this, UIClock.CreateSystem(_dispatcher));
            }
            return _clock;
        }
        set
        {
            _clockSet = true;
            _clock = value;
        }
    }

    /// <summary>帧开始：执行 <see cref="UIClock.ScheduleFrame"/> 登记的回调。</summary>
    internal void RunFrameCallbacks() => (_clock as FrameUIClock)?.RunFrameCallbacks();

    internal bool HasPendingFrameCallbacks => _clock is FrameUIClock { HasPending: true };

    internal MotionEngine Motion => _motion ??= new MotionEngine(this);

    internal MotionEngine? MotionOrNull => _motion;

    internal bool HasActiveMotion => _motion is { HasActiveTracks: true };

    internal bool PrefersReducedMotion =>
        Host?.Window.GetFeature<IReducedMotionPreference>()?.PrefersReducedMotion == true
        || (Pipeline is RenderPipeline rp && rp.StyleEngine.Environment.Media.PrefersReducedMotion);

    internal void TickMotion(double nowSeconds) => _motion?.Tick(nowSeconds);

    /// <summary>本根的图片缓存（解码结果按来源共享、引用计数、异步解码、动画播放）。</summary>
    public ImageCache Images => _images ??= new ImageCache(this);

    internal ImageCache? ImagesOrNull => _images;

    /// <summary>根元素（标签 <c>root</c>，CSS <c>:root</c> 匹配它）。根组件的元素是它的子节点。</summary>
    public Element RootElement { get; }

    public FocusManager FocusManager { get; }

    /// <summary>指针、键盘与文本输入的派发入口。</summary>
    public InputManager Input { get; }

    /// <summary>非编辑文本的鼠标选择（只读文本、代码块等）；输入框使用自身的选区。</summary>
    public TextSelection Selection { get; }

    /// <summary>拖放路由（design/04）：命中、维护当前目标并派发 dragenter / dragover / dragleave / drop。</summary>
    internal DragDropManager DragDrop { get; }

    /// <summary>
    /// 系统外观与输入设置（<c>PlatformBackend.GetService&lt;PlatformSettings&gt;()</c>）；没有平台服务时为 null，
    /// 此时双击间隔等使用 <see cref="PlatformSettings"/> 的默认值。由 <see cref="UIHost"/> 在构造时设置。
    /// </summary>
    internal PlatformSettings? PlatformSettings { get; set; }

    /// <summary>当前媒体查询环境中的主指针是否为粗指针（触屏等）。没有渲染管线时为 false。</summary>
    public bool HasCoarsePrimaryPointer => Pipeline is RenderPipeline p && p.PrimaryPointerCapability == PointerCapability.Coarse;

    /// <summary>窗口的覆盖层：<see cref="Portal"/> 的内容挂在这里，画在常规内容之上（design/23 第 1 层）。</summary>
    public OverlayRoot Overlay { get; }

    /// <summary>
    /// 无障碍语义树（design/10）：惰性创建；只有访问它的 <see cref="AccessibilityTree.Root"/>、查询或连接平台桥时才遍历元素树。
    /// 元素树、焦点或布局变化会使它失效，下一次访问时重建。
    /// </summary>
    public AccessibilityTree Accessibility => _accessibility ??= new AccessibilityTree(this);

    /// <summary>视口（窗口客户区）尺寸，逻辑像素；没有 <see cref="RenderPipeline"/> 时为 0×0。</summary>
    public Size ViewportSize => Pipeline is RenderPipeline p ? p.Viewport : default;

    /// <summary>Build 之后的帧阶段（样式、布局、绘制）；集成前为 null。</summary>
    public FramePipeline? Pipeline { get; set; }

    /// <summary>渲染管线的文本引擎（字体、整形、段落布局）；没有 <see cref="RenderPipeline"/> 时为 null。</summary>
    public TextEngine? TextEngine => Pipeline is RenderPipeline p ? p.TextEngine : null;

    /// <summary>
    /// 平台服务统一入口（owner 绑定为宿主窗口）。无宿主时退回 <c>Application.Current.Platform</c>，
    /// 再退回 <see cref="PlatformServices.Detached"/>；永不为 null。
    /// </summary>
    public PlatformServices Platform => Host?.Platform ?? Application.Current?.Platform ?? PlatformServices.Detached;

    /// <summary>平台 URI / 文件启动器（由宿主窗口提供）；无窗口时为 null。</summary>
    [Obsolete("Use Platform.Launcher.")]
    public Launcher? Launcher => Host?.Platform.Launcher is { IsSupported: true } launcher ? launcher : null;

    /// <summary>平台文件选择与保存服务（由宿主窗口提供）；无窗口时为 null。</summary>
    [Obsolete("Use Platform.Files.")]
    public StorageProvider? StorageProvider => Host?.Platform.Files is { IsSupported: true } files ? files : null;

    /// <summary>已执行的帧数（每次 <see cref="RunFrame"/> 加一）。</summary>
    public long FrameNumber { get; private set; }

    /// <summary>当前挂载的根节点描述。</summary>
    public Node? RootNode { get; private set; }

    /// <summary>首帧前已登记但尚未挂载的根节点（<see cref="SetPendingRoot"/>）。</summary>
    internal Node? PendingRoot => _rootDirty ? _pendingRoot : null;

    /// <summary>当前是否正处于帧构建或帧管线执行期间（此时同步调用 <see cref="RunFrame"/> 会重入报错）。</summary>
    internal bool IsInFrame => _inFrame || _inPipeline;

    /// <summary>
    /// 需要一帧：有待重建的组件，或（存在 <see cref="Pipeline"/> 时）元素上有脏标记，或渲染管线的滚动需要后续的帧
    /// （<see cref="RenderPipeline.NeedsAnimationFrame"/>：平滑滚动、惯性、覆盖式滚动条淡出等），这样 <see cref="UIHost"/>
    /// 以外的宿主也经 <see cref="FrameRequested"/> 得到这些帧。
    /// </summary>
    public bool NeedsFrame =>
        _rootDirty || _dirty.Count > 0 || _dirtyBindings.Count > 0 || _dirtyVisualBindings.Count > 0 || _dirtyComposite.Count > 0 || _dirtyLiveText.Count > 0
        || HasActiveMotion
        || (Pipeline is not null && (RootElement.DirtyFlags != ElementDirtyFlags.None || RootElement.DescendantDirtyFlags != ElementDirtyFlags.None))
        || (Pipeline is RenderPipeline p && (p.NeedsAnimationFrame || p.HasPendingRuleChange))
        || _afterLayout.Count > 0;

    /// <summary>从「不需要帧」变为「需要帧」时触发一次（帧执行中产生的请求在帧末尾统一触发）。</summary>
    public event Action<UIRoot>? FrameRequested;

    /// <summary>运行时诊断（AW1005 Build 中写 State、AW1008 重复 Key ...）。</summary>
    public event Action<UIDiagnostic>? Diagnostic;

    /// <summary>
    /// 没有错误边界捕获的异常。没有订阅者时，异常在引发它的 <see cref="RunFrame"/> / 派发调用结束时重新抛出。
    /// </summary>
    public event Action<UIError>? UnhandledError;

    // ------------------------------------------------------------ 挂载

    /// <summary>挂载根节点（通常是根组件）并立即执行一帧。再次调用会与上一次的根协调。</summary>
    public void Mount(Node root)
    {
        VerifyAccess();
        _pendingRoot = root ?? throw new ArgumentNullException(nameof(root));
        _rootDirty = true;
        RunFrame();
        Host?.OnDirectRootTreeReplaced(RootNode);
    }

    /// <summary>
    /// 登记待挂载（或待卸载，<paramref name="root"/> 为 null）的根节点但不执行帧；随后的 <see cref="RunFrame"/> 完成挂载或卸载。
    /// 宿主在首帧前配置回调或帧内延迟换根时使用。
    /// </summary>
    internal void SetPendingRoot(Node? root)
    {
        VerifyAccess();
        _pendingRoot = root;
        _rootDirty = true;
    }

    /// <summary>卸载全部内容。</summary>
    public void Unmount()
    {
        VerifyAccess();
        _pendingRoot = null;
        _rootDirty = true;
        RunFrame();
        Host?.OnDirectRootTreeReplaced(null);
    }

    // ------------------------------------------------------------ 帧

    /// <summary>执行一帧：重建脏组件（自上而下，每个最多一次）→ 提交（OnMount、副作用）→ <see cref="Pipeline"/>。</summary>
    public void RunFrame()
    {
        VerifyAccess();
        if (_inFrame || _inPipeline) throw new InvalidOperationException("不能在帧执行过程中再次调用 RunFrame。");
        _inFrame = true;
        _frameRequested = false;
        _layoutCompletedRaised = false;
        FrameNumber++;
        try
        {
            if (_rootDirty)
            {
                _rootDirty = false;
                RootNode = _pendingRoot;
                _reconciler.ReconcileChildren(_rootFiber, null, _pendingRoot, null);
            }
            ProcessDirty();
            ProcessDirtyBindings();
            ProcessDirtyVisualBindings();
            Commit();
            FinishDeferred();
            FocusManager.FlushRemovedFocus();
        }
        finally
        {
            _inFrame = false;
        }
        if (Pipeline is { } pipeline)
        {
            // 管线自身打的脏标记（样式差异 → 布局 / 绘制）在本帧内处理，不应再请求下一帧
            _inPipeline = true;
            try
            {
                pipeline.Run(this);
            }
            finally
            {
                _inPipeline = false;
            }
        }
        // 没有标准帧管线（或自定义管线没有报告布局完成）时，在帧末尾报告一次
        if (!_layoutCompletedRaised && HasLayoutCompletedWork)
        {
            _inPipeline = true;
            try
            {
                RaiseLayoutCompleted();
            }
            finally
            {
                _inPipeline = false;
            }
        }
        FlushPostFrame();
        if (NeedsFrame) RaiseFrameRequested();
        ThrowUnhandled();
    }

    // ------------------------------------------------------------ 布局完成（design/23 第 1 层：同一帧内定位浮层）

    List<Action> _afterLayout = new();
    List<Action> _afterLayoutSpare = new();
    List<Action>? _postFrame;
    List<Action>? _postFrameSpare;
    bool _layoutCompletedRaised;

    /// <summary>在当前帧管线结束后于 UI 线程执行一次回调（用于绘制阶段观测到尺寸变更后安全通知组件，不重入绘制）。</summary>
    internal void EnqueuePostFrame(Action callback)
    {
        (_postFrame ??= new List<Action>()).Add(callback);
    }

    void FlushPostFrame()
    {
        if (_postFrame is not { Count: > 0 }) return;
        var batch = _postFrame;
        _postFrame = _postFrameSpare ?? new List<Action>();
        _postFrame.Clear();
        _postFrameSpare = batch;
        try
        {
            for (int i = 0; i < batch.Count; i++)
                batch[i]();
        }
        finally
        {
            batch.Clear();
        }
    }
    List<Component>? _layoutRebuilds;
    bool _collectLayoutRebuilds;

    Action<UIRoot>? _layoutCompleted;

    /// <summary>
    /// 每帧布局（含滚动的几何平移）完成之后、绘制之前触发：此时 <see cref="Element.GetBoundingClientRect"/> 等几何是本帧的结果。
    /// 处理器可以命令式地改变样式（<see cref="Element.SetStyleOverride"/>、<see cref="Element.SetAttributeOverride"/>）或移动焦点，
    /// 帧管线随即重算样式与布局，结果在同一帧内绘制（最多重复 <see cref="RenderPipeline.MaxLayoutCompletedRounds"/> 轮，之后的变化留到下一帧）。
    /// 写 State 引起的重建发生在下一帧。没有 <see cref="RenderPipeline"/> 时在每帧末尾触发。
    /// </summary>
    public event Action<UIRoot>? LayoutCompleted
    {
        add => _layoutCompleted += value;
        remove
        {
            _layoutCompleted -= value;
            _layoutCompletedFor = null;
            _layoutCompletedList = null;
        }
    }

    /// <summary>
    /// 在下一次布局完成时（同 <see cref="LayoutCompleted"/>，在其处理器之前）调用一次 <paramref name="callback"/>，并请求一帧。
    /// 用于挂载后需要计算样式与几何的操作（FocusScope 的自动聚焦、首次定位）。
    /// </summary>
    public void RequestAfterLayout(Action callback)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        _afterLayout.Add(callback);
        RequestFrame();
    }

    internal bool HasLayoutCompletedWork => _layoutCompleted is not null || _afterLayout.Count > 0;

    /// <summary>是否有尚未执行的一次性布局完成回调（回调中新请求的回调在下一轮执行）。</summary>
    internal bool HasPendingAfterLayout => _afterLayout.Count > 0;

    /// <summary>纯合成旁路帧没有执行布局，标记帧末无需补发 <see cref="LayoutCompleted"/>。</summary>
    internal void MarkLayoutCompletedHandled() => _layoutCompletedRaised = true;

    internal bool TryScheduleLayoutRebuild(Component component)
    {
        if (!_collectLayoutRebuilds || !component._mounted || component._unmounting) return false;
        var requested = _layoutRebuilds ??= new List<Component>();
        if (!requested.Contains(component)) requested.Add(component);
        return true;
    }

    internal bool RunLayoutCallbacksAndRebuild(bool allowRebuild)
    {
        // Only explicitly requested measurement-driven rebuilds run here. Ordinary State writes
        // still go through the next frame's dirty queue.
        _collectLayoutRebuilds = allowRebuild;
        try { RaiseLayoutCompleted(); }
        finally { _collectLayoutRebuilds = false; }
        if (_layoutRebuilds is not { Count: > 0 } requested) return false;
        StableSortByDepth(requested);
        try
        {
            _reconciler.BeginLayoutRebuildRound();
            try
            {
                foreach (var component in requested)
                    if (component._mounted && !component._unmounting && !_reconciler.WasBuiltInCurrentLayoutRound(component))
                        _reconciler.RebuildStandalone(component);
            }
            finally
            {
                _reconciler.EndLayoutRebuildRound();
            }
            Commit();
            if (_deferred.Count > 0) FinishDeferred();
            FocusManager.FlushRemovedFocus();
        }
        finally { requested.Clear(); }
        return true;
    }

    /// <summary>由帧管线在布局之后调用：先执行一次性的回调，再触发 <see cref="LayoutCompleted"/>。处理器中的异常交给错误处理。</summary>
    Action<UIRoot>? _layoutCompletedFor;
    Delegate[]? _layoutCompletedList;

    internal void RaiseLayoutCompleted()
    {
        _layoutCompletedRaised = true;
        if (_afterLayout.Count > 0)
        {
            // 回调中新请求的回调进入另一张表，在下一轮（或下一帧）执行
            var list = _afterLayout;
            _afterLayout = _afterLayoutSpare;
            _afterLayoutSpare = list;
            foreach (var cb in list)
            {
                try
                {
                    cb();
                }
                catch (Exception ex)
                {
                    ReportError(ex, null, ErrorPhase.EventHandler);
                }
            }
            list.Clear();
        }
        var handler = _layoutCompleted;
        if (handler is null)
        {
            _layoutCompletedFor = null;
            _layoutCompletedList = null;
            return;
        }
        // 委托不可变：订阅不变时复用上次的调用列表，避免每帧 GetInvocationList 分配数组
        if (!ReferenceEquals(handler, _layoutCompletedFor))
        {
            _layoutCompletedList = handler.GetInvocationList();
            _layoutCompletedFor = handler;
        }
        foreach (Action<UIRoot> h in _layoutCompletedList!)
        {
            try
            {
                h(this);
            }
            catch (Exception ex)
            {
                ReportError(ex, null, ErrorPhase.EventHandler);
            }
        }
    }

    // ------------------------------------------------------------ 滚动锁定与指针屏蔽（模态）

    readonly List<RootRegistration> _scrollLocks = new();
    readonly List<RootRegistration> _pointerBlocks = new();

    /// <summary>
    /// 锁定滚动（Radix <c>RemoveScroll</c>，模态打开时）：根元素（视口）设为 <c>overflow: hidden</c>，用户不能滚动它；
    /// 滚轮在 <paramref name="allowedSubtree"/>（以及更高的覆盖层）之外不派发、不滚动其他容器。计数式：释放全部返回值后恢复。
    /// <paramref name="allowedSubtree"/> 为 null 时只锁定视口。只能在 UI 线程上调用。
    /// </summary>
    public IDisposable LockScroll(Element? allowedSubtree = null)
    {
        VerifyAccess();
        var reg = new RootRegistration(_scrollLocks, allowedSubtree, () => RootElement.SetStyleOverride("overflow", null));
        if (_scrollLocks.Count == 0) RootElement.SetStyleOverride("overflow", "hidden");
        _scrollLocks.Add(reg);
        return reg;
    }

    /// <summary>是否有滚动锁定。</summary>
    public bool IsScrollLockActive => _scrollLocks.Count > 0;

    /// <summary>滚轮作用于 <paramref name="target"/> 时是否被最近一次的滚动锁定阻止。</summary>
    internal bool IsScrollLocked(Element? target)
    {
        if (_scrollLocks.Count == 0) return false;
        var allowed = _scrollLocks[_scrollLocks.Count - 1].Subtree;
        if (allowed is null || !ReferenceEquals(allowed.Root, this)) return false;
        return target is null || !Overlay.IsWithinOrAbove(target, allowed);
    }

    /// <summary>
    /// 屏蔽 <paramref name="allowedSubtree"/> 之外的指针（Radix 的 <c>disableOutsidePointerEvents</c>：body 设 <c>pointer-events: none</c>）：
    /// 命中其外（且不在更高的覆盖层中）的指针事件改为落在根元素上，不改变焦点、不悬停其下的内容；外部点击仍可经
    /// <see cref="InputManager.PreviewPointerDown"/> 观察到。多次屏蔽时最近一次生效。释放返回值以解除。
    /// </summary>
    public IDisposable DisableOutsidePointerEvents(Element allowedSubtree)
    {
        if (allowedSubtree is null) throw new ArgumentNullException(nameof(allowedSubtree));
        VerifyAccess();
        var reg = new RootRegistration(_pointerBlocks, allowedSubtree, null);
        _pointerBlocks.Add(reg);
        return reg;
    }

    /// <summary>是否有指针屏蔽。</summary>
    public bool IsPointerBlockingActive => _pointerBlocks.Count > 0;

    /// <summary><paramref name="hit"/> 是否被最近一次的指针屏蔽挡住（没有命中也算被挡住）。</summary>
    public bool IsPointerBlocked(Element? hit)
    {
        if (_pointerBlocks.Count == 0) return false;
        // 最近一次仍挂在树上的屏蔽生效
        for (int i = _pointerBlocks.Count - 1; i >= 0; i--)
        {
            var allowed = _pointerBlocks[i].Subtree!;
            if (!ReferenceEquals(allowed.Root, this)) continue;
            return hit is null || !Overlay.IsWithinOrAbove(hit, allowed);
        }
        return false;
    }

    /// <summary>反复执行帧直到没有待重建的组件（测试与同步场景使用）。返回执行的帧数。</summary>
    public int RunUntilIdle(int maxFrames = 100)
    {
        int n = 0;
        while ((_rootDirty || _dirty.Count > 0 || _dirtyBindings.Count > 0 || _dirtyVisualBindings.Count > 0 || _dirtyComposite.Count > 0 || _dirtyLiveText.Count > 0) && n < maxFrames)
        {
            RunFrame();
            n++;
        }
        return n;
    }

    internal void ProcessDirtyVisualBindings()
    {
        int rounds = 0;
        while (_dirtyVisualBindings.Count > 0)
        {
            if (++rounds > 10_000) break;
            var batch = _dirtyVisualBindings;
            _dirtyVisualBindings = _dirtyVisualBindingsSpare;
            _dirtyVisualBindingsSpare = batch;
            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    var b = batch[i];
                    b._queued = false;
                    if (!b.Element.IsAttached || !ReferenceEquals(b.Element.Root, this)) continue;
                    if (!ReactiveRuntime.ShouldRun(b)) continue;
                    b.EvaluateAndApply();
                }
            }
            finally
            {
                batch.Clear();
            }
        }
    }

    internal bool HasDirtyComposite => _dirtyComposite.Count > 0;

    internal List<Element> SwapDirtyComposite()
    {
        var list = _dirtyComposite;
        _dirtyComposite = _dirtyCompositeSpare;
        _dirtyCompositeSpare = list;
        _dirtyComposite.Clear();
        return list;
    }

    internal bool HasDirtyLiveText => _dirtyLiveText.Count > 0;

    internal List<Element> SwapDirtyLiveText()
    {
        var list = _dirtyLiveText;
        _dirtyLiveText = _dirtyLiveTextSpare;
        _dirtyLiveTextSpare = list;
        _dirtyLiveText.Clear();
        return list;
    }

    void ProcessDirtyBindings()
    {
        if (_dirtyBindings.Count == 0) return;
        var rt = ReactiveRuntime.Current;
        int rounds = 0;
        while (_dirtyBindings.Count > 0)
        {
            if (++rounds > 10_000) break;
            var batch = _dirtyBindings;
            _dirtyBindings = _dirtyBindingsSpare;
            _dirtyBindingsSpare = batch;
            try
            {
                for (int i = 0; i < batch.Count; i++)
                {
                    var b = batch[i];
                    b._queued = false;
                    if (!ReferenceEquals(b.Element.Root, this)) continue;
                    if (b._status != CellStatus.Dirty && !ReactiveRuntime.ShouldRun(b)) continue;
                    b.EvaluateAndApply(rt);
                }
            }
            finally
            {
                batch.Clear();
            }
        }
    }

    void ProcessDirty()
    {
        int rounds = 0;
        while (_dirty.Count > 0)
        {
            if (++rounds > 10_000) break; // 防御：同一帧内脏集合不断增长
            var batch = _dirty;
            _dirty = _dirtySpare;
            _dirtySpare = batch;
            try
            {
                // 按深度自上而下；同深度保持入队顺序
                StableSortByDepth(batch);
                for (int i = 0; i < batch.Count; i++)
                {
                    var c = batch[i];
                    c._queued = false;
                    if (!c._mounted || c._unmounting) continue;
                    if (c._builtFrame == FrameNumber && !c._extraBuildAllowed)
                    {
                        // 已被父组件在本帧重建且之后没再变脏：无需处理
                        if (!c._forceRebuild && c._observer!._status == CellStatus.Clean) continue;
                        c._queued = true;
                        _deferred.Add(c);
                        continue;
                    }
                    if (!c._forceRebuild && !c._extraBuildAllowed && !ReactiveRuntime.ShouldRun(c._observer!)) continue;
                    _reconciler.RebuildStandalone(c);
                }
            }
            finally
            {
                batch.Clear();
            }
        }
    }

    readonly struct DepthComparer : IComparer<Component>
    {
        public int Compare(Component? a, Component? b) =>
            a!._depth != b!._depth ? a._depth.CompareTo(b._depth) : a._queueSeq.CompareTo(b._queueSeq);
    }

    /// <summary>按深度自上而下，同深度保持入队顺序（已有序时 O(n) 零排序）。</summary>
    static void StableSortByDepth(List<Component> list)
    {
        int n = list.Count;
        if (n <= 1) return;
        var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);
        bool sorted = true;
        for (int i = 1; i < n; i++)
        {
            var prev = span[i - 1];
            var cur = span[i];
            if (prev._depth > cur._depth || (prev._depth == cur._depth && prev._queueSeq > cur._queueSeq))
            {
                sorted = false;
                break;
            }
        }
        if (!sorted) span.Sort(default(DepthComparer));
    }

    /// <summary>一帧内「错误边界切换后备界面 → 提交」的最大轮数（防御 OnError 中反复 Reset 之类的死循环）。</summary>
    const int MaxCommitRounds = 1000;

    void Commit()
    {
        // 提交期间的写入在下一帧生效；唯一的例外是被错误边界捕获的异常：需要在本帧内切换到后备界面，
        // 而后备界面（及其中再次出错时的外层边界）又要提交，因此循环直到稳定
        for (int round = 0; round < MaxCommitRounds; round++)
        {
            for (int i = 0; i < _commit.Count; i++)
            {
                var c = _commit[i];
                if (!c._mounted || c._unmounting) continue;
                if (!c._mountCalled)
                {
                    c._mountCalled = true;
                    try
                    {
                        c.InvokeOnMount();
                    }
                    catch (Exception ex)
                    {
                        ReportError(ex, c, ErrorPhase.Mount);
                    }
                }
                c.RunPendingEffects(this);
            }
            _commit.Clear();
            if (_dirty.Count > 0 && HasExtraBuilds()) ProcessDirty();
            else if (_commit.Count == 0) return;
        }
    }

    bool HasExtraBuilds()
    {
        foreach (var c in _dirty)
            if (c._extraBuildAllowed) return true;
        return false;
    }

    void FinishDeferred()
    {
        if (_deferred.Count == 0)
        {
            _reentrantFrames = 0;
            return;
        }
        if (++_reentrantFrames >= MaxReentrantFrames)
        {
            _reentrantFrames = 0;
            foreach (var c in _deferred)
            {
                c._queued = false;
                c._forceRebuild = false;
                if (c._observer is not null) c._observer._status = CellStatus.Clean;
                ReportDiagnostic(new UIDiagnostic("AW1005", DiagnosticSeverity.Error,
                    "组件 " + c.GetType().Name + " 连续 " + MaxReentrantFrames + " 帧在 Build 阶段被再次弄脏（循环重建），已停止重建它。检查 Build() 是否写入了 State。", c));
                ReportError(new InvalidOperationException("AW1005: 组件 " + c.GetType().Name + " 循环重建。"), c, ErrorPhase.Build);
            }
            _deferred.Clear();
            return;
        }
        foreach (var c in _deferred) _dirty.Add(c);
        _deferred.Clear();
    }

    internal void EnqueueCommit(Component c) => _commit.Add(c);

    // 跨线程封送单独成方法：lambda 捕获了参数，闭包对象在所在方法的入口就会分配；
    // 直接写在下面的 Schedule* 里，UI 线程上的每次调用（逐元素、逐帧）也都会分配。
    void PostRebuild(Component c) => _dispatcher!.Post(() => ScheduleRebuild(c));
    void PostBinding(ElementBindingObserver b) => _dispatcher!.Post(() => ScheduleBinding(b));
    void PostVisualBinding(VisualBindingObserver b) => _dispatcher!.Post(() => ScheduleVisualBinding(b));
    void PostComposite(Element e) => _dispatcher!.Post(() => ScheduleComposite(e));

    /// <summary>把组件排进脏集合并请求一帧。跨线程调用时自动封送到 UI 线程调度器。</summary>
    internal void ScheduleRebuild(Component c)
    {
        if (_dispatcher is not null && !_dispatcher.CheckAccess())
        {
            PostRebuild(c);
            return;
        }
        if (!c._mounted || c._unmounting) return;
        if (!c._queued)
        {
            c._queued = true;
            c._queueSeq = ++_queueSeq;
            _dirty.Add(c);
        }
        RequestFrame();
    }

    // 同一状态可同时唤醒数千个绑定。与 State.Value 一样，只复用本线程已验证的同一调度器。
    bool NeedsDispatch() => _dispatcher is not null &&
        !ReferenceEquals(_dispatcher, ReactiveRuntime.Current.VerifiedDispatcher) && !_dispatcher.CheckAccess();

    // 传播时直接从当前 Element.Root 调用。只有同一已验证调度器可以省去线程静态读取和再次核对根。
    // CheckAccess 和 Post 都可能运行用户代码，走常规路径时仍需重新核对根。
    internal void ScheduleAttachedBinding(ElementBindingObserver b, ReactiveRuntime rt)
    {
        if (_dispatcher is null || ReferenceEquals(_dispatcher, rt.VerifiedDispatcher)) EnqueueBinding(b);
        else ScheduleBinding(b);
    }

    internal void ScheduleBinding(ElementBindingObserver b)
    {
        if (NeedsDispatch())
        {
            PostBinding(b);
            return;
        }
        // 跨线程 Post 等待期间，元素可能仍在同一个根上，但直绑已被移除。
        if (!b.IsDisposed && ReferenceEquals(b.Element.Root, this)) EnqueueBinding(b);
    }

    void EnqueueBinding(ElementBindingObserver b)
    {
        if (!b._queued)
        {
            b._queued = true;
            _dirtyBindings.Add(b);
        }
        // FrameRequested 可同步执行一帧并再次写入 State，保留每次入队后立即请求帧的顺序。
        RequestFrame();
    }

    internal void ScheduleVisualBinding(VisualBindingObserver b)
    {
        if (NeedsDispatch())
        {
            PostVisualBinding(b);
            return;
        }
        if (!ReferenceEquals(b.Element.Root, this)) return;
        if (!b._queued)
        {
            b._queued = true;
            _dirtyVisualBindings.Add(b);
        }
        RequestFrame();
    }

    internal void ScheduleComposite(Element e)
    {
        if (NeedsDispatch())
        {
            PostComposite(e);
            return;
        }
        if (!ReferenceEquals(e.Root, this)) return;
        if (e.Render is { } box)
        {
            if (!box.CompositeQueued)
            {
                box.CompositeQueued = true;
                _dirtyComposite.Add(e);
            }
        }
        else
        {
            _dirtyComposite.Add(e);
        }
        RequestFrame();
    }

    internal void EnqueueLiveText(Element e, RenderBox box)
    {
        if (box.LiveTextQueued) return;
        box.LiveTextQueued = true;
        _dirtyLiveText.Add(e);
    }

    internal void ScheduleLiveText(Element e)
    {
        if (!ReferenceEquals(e.Root, this)) return;
        if (e.Render is { } box) EnqueueLiveText(e, box);
        else _dirtyLiveText.Add(e);
        RequestFrame();
    }

    internal void RequestFrame()
    {
        if (_inFrame || _inPipeline || _frameRequested) return;
        RaiseFrameRequested();
    }

    void RaiseFrameRequested()
    {
        _frameRequested = true;
        try
        {
            FrameRequested?.Invoke(this);
        }
        catch
        {
            _frameRequested = false;
            throw;
        }
    }

    internal void OnElementDirty()
    {
        if (Pipeline is not null) RequestFrame();
    }

    internal event Action? HotReloadApplied;

    /// <summary>热重载通知：按类型过滤标记已挂载组件重建，并刷新样式与视觉。</summary>
    internal void InvalidateForHotReload(Type[]? updatedTypes)
    {
        VerifyAccess();
        bool filterByType = false;
        if (updatedTypes is { Length: > 0 })
        {
            for (int i = 0; i < updatedTypes.Length; i++)
            {
                if (typeof(Component).IsAssignableFrom(updatedTypes[i]))
                {
                    filterByType = true;
                    break;
                }
            }
        }

        if (updatedTypes is null || updatedTypes.Length == 0)
        {
            _styledTypes.Clear();
            RefreshComponentStylesRecursive(_rootFiber, null, new HashSet<Type>());
        }
        else if (filterByType)
        {
            var styledTypes = new List<Type>(_styledTypes);
            foreach (Type styled in styledTypes)
                if (IsUpdatedComponentType(styled, updatedTypes))
                    _styledTypes.Remove(styled);
            RefreshComponentStylesRecursive(_rootFiber, updatedTypes, new HashSet<Type>());
        }

        InvalidateComponentsRecursive(_rootFiber, filterByType ? updatedTypes : null);
        RootElement.MarkDirty(ElementDirtyFlags.Style | ElementDirtyFlags.Paint);
        if (Pipeline is RenderPipeline rp) rp.InvalidateAll();
        HotReloadApplied?.Invoke();
        RequestFrame();
    }

    void RefreshComponentStylesRecursive(Fiber fiber, Type[]? updatedTypes, HashSet<Type> refreshed)
    {
        if (fiber.Kind == FiberKind.Component && fiber.Component is { } c && c._mounted && !c._unmounting)
        {
            var type = c.GetType();
            if ((updatedTypes is null || IsUpdatedComponentType(type, updatedTypes)) && refreshed.Add(type))
                RefreshComponentStyles(c);
        }
        if (fiber.ChildrenStore.Value is Fiber singleChild)
        {
            RefreshComponentStylesRecursive(singleChild, updatedTypes, refreshed);
        }
        else if (fiber.ChildrenStore.Value is List<Fiber> children)
        {
            for (int i = 0; i < children.Count; i++)
                RefreshComponentStylesRecursive(children[i], updatedTypes, refreshed);
        }
    }

    static bool IsUpdatedComponentType(Type type, Type[] updatedTypes)
    {
        // 基类的方法体更新会影响继承其 Build / 样式钩子的派生组件实例。
        for (int i = 0; i < updatedTypes.Length; i++)
            if (updatedTypes[i].IsAssignableFrom(type)) return true;
        return false;
    }

    void InvalidateComponentsRecursive(Fiber fiber, Type[]? updatedTypes)
    {
        if (fiber.Kind == FiberKind.Component && fiber.Component is { } c && c._mounted && !c._unmounting)
        {
            if (updatedTypes is null || IsUpdatedComponentType(c.GetType(), updatedTypes))
            {
                c._forceRebuild = true;
                ScheduleRebuild(c);
            }
        }
        if (fiber.ChildrenStore.Value is Fiber singleChild)
        {
            InvalidateComponentsRecursive(singleChild, updatedTypes);
        }
        else if (fiber.ChildrenStore.Value is List<Fiber> children)
        {
            for (int i = 0; i < children.Count; i++)
                InvalidateComponentsRecursive(children[i], updatedTypes);
        }
    }

    void VerifyAccess() => _dispatcher?.VerifyAccess();

    // ------------------------------------------------------------ 错误与诊断

    /// <summary>
    /// 向 <see cref="Diagnostic"/> 发布一条诊断。管线内部的样式、布局、图片与组件诊断都经过这里；
    /// 应用与集成层（例如运行时 Tailwind 补全）也可以用它把自定义诊断送进 DevTools 控制台。
    /// </summary>
    public void ReportDiagnostic(UIDiagnostic diagnostic)
    {
        if (diagnostic is null) throw new ArgumentNullException(nameof(diagnostic));
        Diagnostic?.Invoke(diagnostic);
    }

    /// <summary>把异常交给最近的错误边界；没有则进入 <see cref="UnhandledError"/>。</summary>
    internal void ReportError(Exception ex, Component? source, ErrorPhase phase)
    {
        Diagnostic?.Invoke(new UIDiagnostic("AW0001", DiagnosticSeverity.Error,
            phase + " 阶段的异常：" + ex.GetType().Name + ": " + ex.Message, source));
        // 边界自身（含后备界面）出错交给更外层
        var start = source is ErrorBoundary ? source._parent : source;
        for (var c = start; c is not null; c = c._parent)
        {
            if (c is ErrorBoundary b && b._mounted && !b._unmounting && b.Capture(ex, source)) return;
        }
        var info = new UIError(ex, source, phase);
        if (UnhandledError is not null) UnhandledError(info);
        else _unhandled.Add(info);
    }

    void ThrowUnhandled()
    {
        if (_unhandled.Count == 0 || _inFrame || _dispatchDepth > 0) return;
        var errors = _unhandled.ToArray();
        _unhandled.Clear();
        if (errors.Length == 1) ExceptionDispatchInfo.Capture(errors[0].Exception).Throw();
        var list = new Exception[errors.Length];
        for (int i = 0; i < errors.Length; i++) list[i] = errors[i].Exception;
        throw new AggregateException("界面中发生了多个未处理的异常。", list);
    }

    /// <summary>事件派发的外层包装：派发结束后重新抛出未处理的异常。</summary>
    internal void BeginDispatch()
    {
        VerifyAccess();
        _dispatchDepth++;
    }

    internal void EndDispatch()
    {
        _dispatchDepth--;
        ThrowUnhandled();
    }

    // ------------------------------------------------------------ 组件样式

    readonly struct ComponentStyleKey : IEquatable<ComponentStyleKey>
    {
        public ComponentStyleKey(Type type, bool isGlobal)
        {
            Type = type;
            IsGlobal = isGlobal;
        }

        public Type Type { get; }
        public bool IsGlobal { get; }

        public bool Equals(ComponentStyleKey other) => Type == other.Type && IsGlobal == other.IsGlobal;
        public override bool Equals(object? obj) => obj is ComponentStyleKey other && Equals(other);
        public override int GetHashCode() => (Type.GetHashCode() * 397) ^ IsGlobal.GetHashCode();
    }

    readonly HashSet<Type> _styledTypes = new();
    // 每个组件类型的 scoped/global 钩子当前贡献的文本；相同文本只产生一张物理样式表。
    readonly Dictionary<ComponentStyleKey, string> _componentStyleTexts = new();
    // 计数的是逻辑引用（组件类型贡献），不是物理样式表：共享同一段 CSS 的派生类型也各占一份。
    readonly Dictionary<string, int> _styleTextCounts = new(StringComparer.Ordinal);
    readonly List<ComponentStyleSheet> _componentStyles = new();

    /// <summary>已登记的组件样式表，按首次挂载的顺序（热重载替换时保留原位置）。</summary>
    public IReadOnlyList<ComponentStyleSheet> ComponentStyleSheets => _componentStyles;

    /// <summary>组件实例首次挂载：每个组件类型只读取一次样式钩子；相同的文本（例如派生类型继承了基类的样式）只登记一次。</summary>
    internal void RegisterComponentStyles(Component c)
    {
        var type = c.GetType();
        if (!_styledTypes.Add(type)) return;
        if (!TryReadComponentStyles(c, out string? scoped, out string? global)) return;
        SetComponentStyle(type, global, isGlobal: true);
        SetComponentStyle(type, scoped, isGlobal: false);
    }

    /// <summary>热重载时重新读取已挂载组件的样式钩子，并原位替换、添加或移除对应样式表。</summary>
    void RefreshComponentStyles(Component c)
    {
        if (!TryReadComponentStyles(c, out string? scoped, out string? global)) return;
        var type = c.GetType();
        SetComponentStyle(type, global, isGlobal: true);
        SetComponentStyle(type, scoped, isGlobal: false);
    }

    bool TryReadComponentStyles(Component c, out string? scoped, out string? global)
    {
        try
        {
            scoped = c.ScopedStyleSheet;
            global = c.GlobalStyleSheet;
            if (HotReloadFeature.IsEnabled)
            {
                HotReloadRegistry.ApplyStyleOverrides(c.GetType(), ref scoped, ref global);
            }
            return true;
        }
        catch (Exception ex)
        {
            scoped = null;
            global = null;
            ReportError(ex, c, ErrorPhase.Build);
            return false;
        }
    }

    void SetComponentStyle(Type type, string? text, bool isGlobal)
    {
        string? newText = string.IsNullOrEmpty(text) ? null : text;
        var key = new ComponentStyleKey(type, isGlobal);
        bool hadOld = _componentStyleTexts.TryGetValue(key, out string? oldText);
        if (hadOld && string.Equals(oldText, newText, StringComparison.Ordinal)) return;
        if (!hadOld && newText is null) return;

        // 唯一使用者把 A 改成 B，且 B 尚未登记：直接原位替换物理样式表，保持级联顺序。
        if (hadOld && oldText is not null && newText is not null
            && _styleTextCounts.TryGetValue(oldText, out int oldCount) && oldCount == 1
            && !_styleTextCounts.ContainsKey(newText))
        {
            int replaceIndex = FindComponentStyleIndexByText(oldText);
            if (replaceIndex >= 0)
            {
                var previous = _componentStyles[replaceIndex];
                var replacement = new ComponentStyleSheet(type, newText, isGlobal);
                _componentStyles[replaceIndex] = replacement;
                _styleTextCounts.Remove(oldText);
                _styleTextCounts[newText] = 1;
                _componentStyleTexts[key] = newText;
                Pipeline?.OnComponentStyleSheetUpdated(this, previous, replacement);
                return;
            }
        }

        if (hadOld && oldText is not null) ReleaseStyleText(oldText);
        if (newText is not null) AddComponentStyle(type, newText, isGlobal);

        if (newText is null) _componentStyleTexts.Remove(key);
        else _componentStyleTexts[key] = newText;
    }

    int FindComponentStyleIndexByText(string text)
    {
        for (int i = 0; i < _componentStyles.Count; i++)
            if (string.Equals(_componentStyles[i].Text, text, StringComparison.Ordinal)) return i;
        return -1;
    }

    void AddComponentStyle(Type type, string text, bool isGlobal)
    {
        if (_styleTextCounts.TryGetValue(text, out int count) && count > 0)
        {
            _styleTextCounts[text] = count + 1;
            return;
        }

        var sheet = new ComponentStyleSheet(type, text, isGlobal);
        _componentStyles.Add(sheet);
        _styleTextCounts[text] = 1;
        Pipeline?.OnComponentStyleSheet(this, sheet);
    }

    void ReleaseStyleText(string text)
    {
        if (!_styleTextCounts.TryGetValue(text, out int count)) return;
        if (count > 1)
        {
            _styleTextCounts[text] = count - 1;
            return;
        }

        _styleTextCounts.Remove(text);
        int index = FindComponentStyleIndexByText(text);
        if (index < 0) return;
        var previous = _componentStyles[index];
        _componentStyles.RemoveAt(index);
        Pipeline?.OnComponentStyleSheetUpdated(this, previous, null);
    }

    // ------------------------------------------------------------ 观察者

    public void AddObserver(ElementTreeObserver observer)
    {
        if (observer is null) throw new ArgumentNullException(nameof(observer));
        _observers.Add(observer);
    }

    public void RemoveObserver(ElementTreeObserver observer) => _observers.Remove(observer);

    internal bool HasTreeObservers => _observers.Count > 0;

    internal void OnSubtreeRemoved(Element parent, Element removed)
    {
        FocusManager.OnSubtreeRemoved(parent, removed);
        Input.OnSubtreeRemoved(parent, removed);
    }

    internal void NotifyChildInserted(Element parent, Element child)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnChildInserted(parent, child);
    }

    internal void NotifyChildRemoved(Element parent, Element child)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnChildRemoved(parent, child);
    }

    internal void NotifyChildMoved(Element parent, Element child, Element? before)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnChildMoved(parent, child, before);
    }

    internal void NotifyIdChanged(Element e, string? oldId)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnIdChanged(e, oldId);
    }

    internal void NotifyClassesChanged(Element e)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnClassesChanged(e);
    }

    internal void NotifyAttributeChanged(Element e, string name, string? oldValue)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnAttributeChanged(e, name, oldValue);
    }

    internal void NotifyInlineStyleChanged(Element e)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnInlineStyleChanged(e);
    }

    /// <summary>伪状态变化是否可能改变元素自身的样式；没有接入 <see cref="RenderPipeline"/> 时保守地返回 true。</summary>
    internal bool PseudoStatesAffectStyle(Element e, PseudoStates changed)
        => Pipeline is not RenderPipeline p || p.PseudoStatesAffectStyle(this, e, changed);

    internal void NotifyPseudoStatesChanged(Element e, PseudoStates old)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnPseudoStatesChanged(e, old);
    }

    internal void NotifyTextChanged(Element e)
    {
        Selection.OnTextChanged(e);
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnTextChanged(e);
    }

    internal void NotifyPropertyChanged(Element e, string name)
    {
        if (_observers.Count == 0) return;
        foreach (var o in _observers) o.OnPropertyChanged(e, name);
    }
}
