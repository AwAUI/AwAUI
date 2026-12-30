using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>组件诊断快照的一条条目（Props 或响应式状态，用于 DevTools <c>Components</c> 域；零反射、NativeAOT 友好）。</summary>
public readonly struct ComponentDiagnosticEntry
{
    public ComponentDiagnosticEntry(string name, string typeName, string value)
    {
        Name = name ?? "";
        TypeName = typeName ?? "";
        Value = value ?? "";
    }

    public string Name { get; }
    public string TypeName { get; }
    public string Value { get; }
}

/// <summary>
/// 组件：<c>UI = f(state)</c>（design/05、12）。组件类既是描述（父组件 <c>new TodoRow { Todo = t }</c>）也是存活实例（持有 State）：
/// 首次出现的对象成为存活实例；之后同类型同 Key 的新对象只是 Props 载体，由生成的 <see cref="AdoptProps"/> 拷贝 Props 后丢弃，
/// <see cref="PropsEqual"/> 为真且自身无脏依赖时整棵子树跳过。
/// <para>
/// Props = 组件上声明的公共可写实例属性。把组件类声明为 <c>partial</c>，源生成器（AwAUI.Generators）即生成
/// <see cref="PropsEqual"/>、<see cref="AdoptProps"/>、<see cref="CanAdoptProps"/>；<c>.awaui</c> 编译器用同一套逻辑直接产出它们。
/// </para>
/// <para>
/// 生命周期顺序：<c>Build()</c> 在帧的 Build 阶段执行；<see cref="OnMount"/> 与 <see cref="UseEffect"/> 的副作用在本帧全部元素变更完成后
/// （提交阶段）执行，子组件先于父组件，同一组件先 <see cref="OnMount"/> 后副作用（按声明顺序）。卸载时同样子组件先于父组件：
/// 每个组件先按声明顺序执行副作用的清理函数，再调用 <see cref="OnUnmount"/>；整个被移除子树的回调都执行完之后，
/// 元素才从树上摘离、<see cref="Ref{T}"/> 才被清空，因此 <see cref="OnUnmount"/> 中仍可访问自己的元素。
/// 已卸载的实例可以再次挂载（被缓存的实例、<see cref="ErrorBoundary.Reset"/> 后重新渲染的子内容）：它保留自己的 State，
/// 并重新收到 <see cref="OnMount"/> 与副作用，与之前的 <see cref="OnUnmount"/> 成对。同一实例不能同时挂载在两处。
/// </para>
/// </summary>
public abstract class Component : Node
{
    /// <summary>
    /// 挂载后才按需分配的存活状态（复用响应式观察者对象，零额外堆分配）；
    /// 未挂载的短命 Props 载体（如大列表重建中 99.8% 被 <see cref="PropsEqual"/> 跳过的临时对象）不携带任何运行时字段，实例体积缩减约 67%。
    /// 若载体通过 <see cref="SetRef{TComponent, TRef}"/> 绑定了 <see cref="Ref{T}"/>，则在挂载前直接借用同一 8B 引用槽保存，挂载时迁入 <see cref="ComponentObserver.Ref"/>。
    /// </summary>
    union ComponentSlot(ComponentObserver, IComponentRef);
    ComponentSlot _slot;

    internal ComponentObserver? _live
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot.Value as ComponentObserver;
    }

    internal IComponentRef? _componentRef
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slot.Value is ComponentObserver l ? l.Ref : _slot.Value as IComponentRef;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            if (_slot.Value is ComponentObserver l) l.Ref = value;
            else if (value is not null) _slot = value;
            else _slot = default;
        }
    }

    internal UIRoot? _root
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.Root;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Root = value; else if (value is not null) EnsureLive().Root = value; }
    }

    internal Fiber? _fiber
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.Fiber;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Fiber = value; else if (value is not null) EnsureLive().Fiber = value; }
    }

    internal Component? _parent
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.Parent;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Parent = value; else if (value is not null) EnsureLive().Parent = value; }
    }

    internal int _depth
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.Depth ?? 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => EnsureLive().Depth = value;
    }

    internal ComponentObserver? _observer
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live;
    }

    internal bool _mounted
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { Mounted: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Mounted = value; else if (value) EnsureLive().Mounted = true; }
    }

    internal bool _unmounting
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { Unmounting: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Unmounting = value; else if (value) EnsureLive().Unmounting = true; }
    }

    internal bool _mountCalled
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { MountCalled: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.MountCalled = value; else if (value) EnsureLive().MountCalled = true; }
    }

    internal bool _queued
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { Queued: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.Queued = value; else if (value) EnsureLive().Queued = true; }
    }

    internal long _queueSeq
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.QueueSeq ?? 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => EnsureLive().QueueSeq = value;
    }

    internal bool _forceRebuild
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { ForceRebuild: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.ForceRebuild = value; else if (value) EnsureLive().ForceRebuild = true; }
    }

    internal bool _extraBuildAllowed
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live is { ExtraBuildAllowed: true };
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.ExtraBuildAllowed = value; else if (value) EnsureLive().ExtraBuildAllowed = true; }
    }

    internal long _builtFrame
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.BuiltFrame ?? -1;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.BuiltFrame = value; else if (value != -1) EnsureLive().BuiltFrame = value; }
    }

    internal long _layoutBuiltRound
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _live?.LayoutBuiltRound ?? 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set { if (_live is { } l) l.LayoutBuiltRound = value; else if (value != 0) EnsureLive().LayoutBuiltRound = value; }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ComponentObserver EnsureLive()
    {
        if (_slot.Value is ComponentObserver existing) return existing;
        var live = new ComponentObserver(this) { Ref = _slot.Value as IComponentRef };
        _slot = live;
        return live;
    }

    /// <summary>
    /// 将组件实例引用 <paramref name="target"/> 绑定到组件描述 <paramref name="component"/> 上：
    /// 协调器在挂载时把存活组件实例写入 <see cref="Ref{T}.Current"/>，后续帧载体更新时保持指向存活实例（并在引用更换时同步切换），卸载时清空。
    /// 由 <c>.awaui</c> 标记的 <c>@ref</c> 生成代码调用，手写 C# 可使用 <see cref="ComponentRefExtensions.WithRef{TComponent, TRef}"/>。
    /// </summary>
    public static void SetRef<TComponent, TRef>(TComponent component, Ref<TRef>? target)
        where TComponent : Component, TRef
        where TRef : class
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        component._componentRef = target;
    }

    /// <summary>
    /// <see cref="SetRef{TComponent, TRef}"/> 的基类重载：用于绑定 <see cref="Ref{Component}"/> 或字面量 <c>null</c>。
    /// </summary>
    public static void SetRef(Component component, Ref<Component>? target)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        component._componentRef = target;
    }

    /// <summary>产出界面描述。只读取 State 与 Props，不写 State（AW1005）。</summary>
    protected abstract Node Build();

    /// <summary>首次 Build 成功且元素已挂到树上之后调用（提交阶段）。</summary>
    protected virtual void OnMount() { }

    /// <summary>从树上移除前调用（副作用清理之后）。</summary>
    protected virtual void OnUnmount() { }

    /// <summary>页面第一次进入导航前景时调用；<see cref="NavigationEventArgs.Parameter"/> 是导航参数。</summary>
    protected virtual void OnNavigatedTo(NavigationEventArgs args) { }

    /// <summary>页面离开导航前景时调用：可能是被新页面覆盖（进入后台），也可能是被弹出销毁。</summary>
    protected virtual void OnNavigatedFrom(NavigationEventArgs args) { }

    /// <summary>上方页面弹出后，本页面重新回到导航前景时调用；<see cref="NavigationEventArgs.Result"/> 是弹出页面携带的结果。</summary>
    protected virtual void OnNavigatedBackTo(NavigationEventArgs args) { }

    /// <summary>返回、替换或弹到根之前询问页面是否允许离开；只有栈顶页面会被询问。默认允许。</summary>
    protected virtual Task<bool> CanNavigateAway(NavigatingEventArgs args) => Task.FromResult(true);

    /// <summary>
    /// 判断载体 <paramref name="other"/> 的 Props 是否与本实例相同。由源生成器为 partial 组件实现：
    /// 逐个 Prop 用 <see cref="EqualityComparer{T}.Default"/> 比较（委托因此按「同一方法 + 同一目标」比较）。
    /// 默认（没有 Props 的组件）为 true。
    /// </summary>
    protected virtual bool PropsEqual(Component other) => true;

    /// <summary>把载体 <paramref name="other"/> 的 Props 拷贝到本实例。由源生成器实现。</summary>
    protected virtual void AdoptProps(Component other) { }

    /// <summary>
    /// 能否通过 <see cref="AdoptProps"/> 接收载体的 Props。只读（<c>init</c>）Props 无法在实例上更新：
    /// 生成的实现在它们变化时返回 false，协调器随之重新挂载该组件（State 重置）。默认 true。
    /// </summary>
    protected virtual bool CanAdoptProps(Component other) => true;

    /// <summary>
    /// 组件的作用域样式表文本（<c>.awaui</c> 的 <c>&lt;style&gt;</c>，选择器已由编译器附加作用域属性选择器）；没有为 null。
    /// 某个组件类型的实例第一次挂载到一个 <see cref="UIRoot"/> 时读取一次，作为 Author 来源的样式表加入该根的帧管线
    /// （按首次挂载的顺序，在根的生命期内保留）。<c>.awaui</c> 编译器生成的组件覆盖它；手写组件也可以覆盖（返回常量文本）。
    /// </summary>
    protected internal virtual string? ScopedStyleSheet => null;

    /// <summary>组件的全局样式表文本（<c>.awaui</c> 的 <c>&lt;style global&gt;</c>，不限定作用域）；没有为 null。注册方式同 <see cref="ScopedStyleSheet"/>。</summary>
    protected internal virtual string? GlobalStyleSheet => null;

    // ------------------------------------------------------------ 公共信息

    /// <summary>是否已挂载（存活实例）。</summary>
    public bool IsMounted => _mounted;

    /// <summary>所属 UI 根；未挂载时为 null。</summary>
    public UIRoot? Root => _root;

    /// <summary>
    /// 平台服务统一入口（剪贴板、文件选择器、Launcher、消息框……），owner 绑定为组件所在窗口；
    /// 未挂载时退回 <c>Application.Current.Platform</c>。永不为 null。
    /// </summary>
    protected PlatformServices Platform => _root?.Platform ?? Application.Current?.Platform ?? PlatformServices.Detached;

    /// <summary>
    /// 承载本组件的顶层窗口；无窗口宿主（测试、服务端渲染）上为 null。自绘标题栏推荐使用
    /// <see cref="WindowDecorations.ExtendClientArea"/> 配合 <c>data-window-region="caption"</c> 触发原生拖动与贴靠，
    /// 按钮回调通过本属性调用 <c>HostWindow?.Minimize()</c> / <c>ToggleMaximize()</c> / <c>Close()</c>；
    /// 无边框浮窗（<see cref="WindowDecorations.None"/>）亦可在按下事件中调用 <c>HostWindow?.BeginDragMove()</c>。
    /// </summary>
    protected Window? HostWindow => _root?.Host?.TopLevel;

    /// <summary>
    /// 应用级窗口管理器（design/35，D76）：优先读取祖先 <see cref="Provide{T}"/> 注入的 <see cref="WindowManager"/>
    /// （便于测试替身），否则回落至 <see cref="Application.Current"/> 的默认窗口管理器。
    /// </summary>
    protected WindowManager? WindowManager => TryUse<WindowManager>(out var mgr) ? mgr : Application.Current?.WindowManager;

    /// <summary>组件树中最近的祖先组件（DevTools、上下文与错误边界沿它查找）。</summary>
    public Component? ParentComponent => _parent;

    /// <summary>组件产出的顶层元素（按树序；片段与子组件展开）。</summary>
    public IReadOnlyList<Element> GetRootElements()
    {
        var list = new List<Element>();
        if (_fiber is not null) Reconciler.CollectHosts(_fiber, list);
        return list;
    }

    // ------------------------------------------------------------ 组件内工具

    /// <summary>
    /// 声明副作用：在 <c>Build()</c> 中调用，按调用顺序识别。首次提交、或 <paramref name="deps"/> 与上一次不同（逐项 <see cref="object.Equals(object, object)"/>）时，
    /// 在提交阶段先执行上一次返回的清理函数再执行 <paramref name="effect"/>；卸载时执行最后一次的清理函数。
    /// 不传 deps 表示只在挂载时执行一次。副作用函数不追踪 State 依赖（由 deps 驱动）。
    /// </summary>
    protected void UseEffect(Func<Action?> effect, params object?[] deps)
    {
        if (effect is null) throw new ArgumentNullException(nameof(effect));
        var live = _live;
        if (live is null || !live.InBuild) throw new InvalidOperationException("UseEffect 只能在 Build() 中调用。需要一次性的初始化请重写 OnMount。");
        deps ??= Array.Empty<object?>();
        var effects = live.Effects ??= new List<EffectSlot>();
        EffectSlot slot;
        if (live.EffectCursor < effects.Count)
        {
            slot = effects[live.EffectCursor];
        }
        else
        {
            slot = new EffectSlot();
            effects.Add(slot);
        }
        live.EffectCursor++;
        slot.Remove = false;
        bool changed = !slot.HasRun || !DepsEqual(slot.Deps, deps);
        slot.Pending = changed ? effect : null;
        slot.PendingDeps = changed ? deps : null;
    }

    /// <summary>读取最近的祖先 <see cref="Provide{T}"/> 提供的值；在 <c>Build()</c> 中读取会登记依赖，值变化时本组件重建。找不到时抛出异常。</summary>
    protected T Use<T>()
    {
        if (TryUse<T>(out var value)) return value;
        throw new InvalidOperationException("没有祖先组件提供类型为 " + typeof(T).Name + " 的上下文（用 Provide<T>(value, child) 提供）。");
    }

    /// <summary>读取最近祖先 <see cref="NavigationHost"/> 提供的导航服务；没有导航宿主时抛出异常。</summary>
    protected Navigator UseNavigator() => Use<Navigator>();

    /// <summary>读取上下文；找不到时返回 false。</summary>
    protected bool TryUse<T>(out T value)
    {
        for (var c = _parent; c is not null; c = c._parent)
        {
            if (c is ContextProvider<T> p)
            {
                value = p.Read();
                return true;
            }
        }
        value = default!;
        return false;
    }

    /// <summary>
    /// 从本组件（含自身）向祖先查找最近的 <see cref="Context.Provide{T}"/> 值；找不到时返回 false。
    /// 与 <see cref="TryUse{T}"/> 不同，本方法包含自身：元素由提供者直接产出时（<c>Provide(value, element)</c>），
    /// <see cref="Element.Owner"/> 就是 <see cref="ContextProvider{T}"/> 本身，因此供手势竞技场等运行时按元素回溯设置。
    /// </summary>
    internal bool TryGetContext<T>(out T value)
    {
        for (Component? c = this; c is not null; c = c._parent)
        {
            if (c is ContextProvider<T> p)
            {
                value = p.Read();
                return true;
            }
        }
        value = default!;
        return false;
    }

    /// <summary>向 <paramref name="child"/> 子树提供上下文值（用 <see cref="Use{T}"/> 读取）。</summary>
    protected static Node Provide<T>(T value, Node child) => Context.Provide(value, child);

    /// <summary>
    /// 向 <paramref name="child"/> 子树提供作用域隔离的响应式 Store（首次挂载时通过 <paramref name="factory"/> 创建，
    /// 作用域卸载时自动释放；后代通过 <see cref="UseStore{TStore}()"/> 或 <see cref="Use{T}"/> 获取）。
    /// </summary>
    protected static Node ProvideStore<TStore>(Func<TStore> factory, Node child) where TStore : class =>
        Context.ProvideStore(factory, child);

    /// <summary>
    /// 向 <paramref name="child"/> 子树提供作用域隔离的响应式 Store（首次挂载时无参构造创建，卸载时自动释放）。
    /// </summary>
    protected static Node ProvideStore<TStore>(Node child) where TStore : class, new() =>
        Context.ProvideStore<TStore>(child);

    /// <summary>
    /// 向 <paramref name="child"/> 子树提供外部创建的响应式 Store 实例（默认不接管释放；需要随卸载释放时设 <paramref name="disposeOnUnmount"/> 为 true）。
    /// </summary>
    protected static Node ProvideStore<TStore>(TStore instance, Node child, bool disposeOnUnmount = false) where TStore : class =>
        Context.ProvideStore(instance, child, disposeOnUnmount);

    /// <summary>
    /// 获取响应式 Store（Pinia / Zustand + Provide/Inject 融合解析）：
    /// 优先命中最近的祖先 <see cref="StoreProvider{TStore}"/> / <see cref="Provide{T}"/>，
    /// 其次命中祖先提供的 <see cref="StoreRegistry"/>，最后回落到全局 <see cref="Stores.Default"/>（无需顶层 Provider 也可一行读取）。
    /// </summary>
    protected TStore UseStore<TStore>() where TStore : class, new()
    {
        if (TryUse<TStore>(out var scoped)) return scoped;
        if (TryUse<StoreRegistry>(out var registry)) return registry.Get<TStore>();
        return Stores.Default.Get<TStore>();
    }

    /// <summary>
    /// 获取响应式 Store（带自定义回落工厂，适合有构造函数参数的 Store 且零反射）：
    /// 优先命中最近祖先作用域，其次祖先 <see cref="StoreRegistry"/>，最后全局 <see cref="Stores.Default"/>。
    /// </summary>
    protected TStore UseStore<TStore>(Func<TStore> fallbackFactory) where TStore : class
    {
        if (fallbackFactory is null) throw new ArgumentNullException(nameof(fallbackFactory));
        if (TryUse<TStore>(out var scoped)) return scoped;
        if (TryUse<StoreRegistry>(out var registry)) return registry.Get(fallbackFactory);
        return Stores.Default.Get(fallbackFactory);
    }

    /// <summary>尝试获取已提供或已注册的响应式 Store；不存在时不自动创建并返回 false。</summary>
    protected bool TryUseStore<TStore>(out TStore store) where TStore : class
    {
        if (TryUse(out store)) return true;
        if (TryUse<StoreRegistry>(out var registry) && registry.TryGet(out store)) return true;
        return Stores.Default.TryGet(out store);
    }

    /// <summary>条件类名：<c>Cx("tab", ("active", isActive))</c>。</summary>
    protected static ClassValue Cx(string? baseClasses, params (string Name, bool On)[] conditional) => ClassValue.Cx(baseClasses, conditional);

    /// <summary>条件类名：<c>Cx(("a", x), ("b", y))</c>。</summary>
    protected static ClassValue Cx(params (string Name, bool On)[] conditional) => ClassValue.Cx(null, conditional);

    /// <summary>强制在下一帧重建（通常不需要：读取的 State 变化会自动重建）。</summary>
    protected void Invalidate()
    {
        if (!_mounted) return;
        _forceRebuild = true;
        _root?.ScheduleRebuild(this);
    }

    // ------------------------------------------------------------ 源生成 [State] / [Motion] / [Computed] 零载体分配槽位（design/39 D85/D86）

    /// <summary>由 <c>[State]</c> 源生成属性 getter 调用：无活跃观察者时零分配直接返回；挂载后的载体才按需创建槽位。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void __TrackStateSlot(int slot, int slotCount)
    {
        var rt = ReactiveRuntime.Current;
        if (rt.CurrentObserver is null) return;
        var live = EnsureLive();
        var arr = live.StateSlots ??= new ReactiveSlotCell?[slotCount];
        var cell = arr[slot] ??= new ReactiveSlotCell();
        rt.Track(cell);
    }

    /// <summary>由 <c>[State]</c> 源生成属性 setter 调用：从未被订阅时仅递增全局版本，零槽位分配。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void __NotifyStateSlot(int slot)
    {
        if (_live?.StateSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell)
            cell.BumpAndPropagate();
        else
            ReactiveRuntime.Current.GlobalVersion++;
    }

    /// <summary>检查当前线程是否需要经本组件所在 UI 线程调度器封送写入。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected bool __NeedsStateMarshal(out Threading.IDispatcher? dispatcher)
    {
        var d = _root?.Dispatcher ?? ReactiveRuntime.Current.Dispatcher ?? Reactive.DefaultDispatcher;
        if (d is not null && !d.CheckAccess())
        {
            dispatcher = d;
            return true;
        }
        dispatcher = null;
        return false;
    }

    /// <summary>由 <c>[Motion]</c> 源生成属性 getter 调用：在 <c>BindVisual</c> 中读取时自动登记到对应 <see cref="MotionSlotCell"/>。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void __TrackMotionSlot(int slot, int slotCount)
    {
        var rt = ReactiveRuntime.Current;
        if (rt.CurrentObserver is null) return;
        var cell = EnsureMotionSlot(slot, slotCount);
        rt.Track(cell);
    }

    /// <summary>由 <c>[Motion]</c> 源生成属性 setter 调用：停止正在运行的物理轨道并通知视觉绑定直通快路径。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected void __NotifyMotionSlot(int slot)
    {
        if (_live?.MotionSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell)
        {
            _root?.MotionOrNull?.StopBySink(cell);
            cell.NotifyChanged();
        }
    }

    /// <summary>返回指定 <c>[Motion]</c> 槽位的零分配伴生动画控制器。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected MotionHandle __GetMotionHandle(int slot, int slotCount) => new(this, slot, slotCount);

    /// <summary>由 <c>[Motion]</c> 源生成器重写，供 <see cref="MotionEngine"/> 零委托分配回写原生字段。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    protected virtual void __WriteMotionSlotField(int slot, float value) { }

    /// <summary>由 <c>[Motion]</c> 源生成器重写，供 <see cref="MotionHandle"/> 零委托分配读取原生字段。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    protected virtual float __ReadMotionSlotField(int slot) => 0f;

    /// <summary>由 <c>[Computed]</c> 源生成属性调用：在 <c>_live.ComputedSlots</c> 上惰性缓存派生值。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T __GetComputedSlot<T>(int slot, int slotCount, Func<T> compute)
    {
        var live = EnsureLive();
        var arr = live.ComputedSlots ??= new ReactiveCell?[slotCount];
        var cell = (Computed<T>?)arr[slot];
        if (cell is null)
        {
            cell = new Computed<T>(compute);
            arr[slot] = cell;
        }
        return cell.Value;
    }

    MotionSlotCell EnsureMotionSlot(int slot, int slotCount)
    {
        var live = EnsureLive();
        var arr = live.MotionSlots ??= new MotionSlotCell?[slotCount];
        return arr[slot] ??= new MotionSlotCell(this, slot);
    }

    internal void __SetMotionSlotFromEngine(int slot, float value)
    {
        __WriteMotionSlotField(slot, value);
        if (_live?.MotionSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell)
            cell.NotifyChanged();
    }

    internal float __PeekMotionSlot(int slot) => __ReadMotionSlotField(slot);

    internal bool __IsMotionAnimating(int slot)
    {
        if (_root?.MotionOrNull is not { } m) return false;
        if (_live?.MotionSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell)
            return m.IsAnimating(cell, out _);
        return false;
    }

    internal float __GetMotionVelocity(int slot)
    {
        if (_root?.MotionOrNull is not { } m) return 0f;
        if (_live?.MotionSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell && m.IsAnimating(cell, out float v))
            return v;
        return 0f;
    }

    internal void __StartMotionSpring(int slot, int slotCount, float target, in SpringConfig config, Action? onComplete)
    {
        var cell = EnsureMotionSlot(slot, slotCount);
        float from = __ReadMotionSlotField(slot);
        if (_root is not { } root)
        {
            __SetMotionSlotFromEngine(slot, target);
            onComplete?.Invoke();
            return;
        }
        float vel = __GetMotionVelocity(slot);
        root.Motion.StartSpring(cell, from, vel, target, in config, onComplete);
    }

    internal void __StartMotionDecay(int slot, int slotCount, float initialVelocity, float deceleration, float? min, float? max, Action? onComplete)
    {
        var cell = EnsureMotionSlot(slot, slotCount);
        float from = __ReadMotionSlotField(slot);
        if (_root is not { } root)
        {
            onComplete?.Invoke();
            return;
        }
        root.Motion.StartDecay(cell, from, initialVelocity, deceleration, min, max, onComplete);
    }

    internal void __StartMotionTween(int slot, int slotCount, float target, float durationSeconds, Action? onComplete)
    {
        var cell = EnsureMotionSlot(slot, slotCount);
        float from = __ReadMotionSlotField(slot);
        if (_root is not { } root)
        {
            __SetMotionSlotFromEngine(slot, target);
            onComplete?.Invoke();
            return;
        }
        root.Motion.StartTween(cell, from, target, durationSeconds, onComplete);
    }

    internal void __StopMotionSlot(int slot)
    {
        if (_root?.MotionOrNull is not { } m) return;
        if (_live?.MotionSlots is { } arr && (uint)slot < (uint)arr.Length && arr[slot] is { } cell)
            m.StopBySink(cell);
    }

    internal void StopAllMotionSlots(UIRoot root)
    {
        if (_live?.MotionSlots is not { } arr || root.MotionOrNull is not { } m) return;
        for (int i = 0; i < arr.Length; i++)
            if (arr[i] is { } cell) m.StopBySink(cell);
    }

    /// <summary>
    /// Rebuilds after the current layout callbacks and before paint when called from a layout callback
    /// on the standard pipeline. Use for children whose identity depends on the measured viewport,
    /// such as virtualized rows. Outside that phase, behaves like <see cref="Invalidate"/>.
    /// </summary>
    protected void InvalidateFromLayout()
    {
        if (_root?.TryScheduleLayoutRebuild(this) != true) Invalidate();
    }

    // ------------------------------------------------------------ 源生成 @inject / [Inject] 零载体分配服务解析（Issue #54）

    /// <summary>由 <c>@inject T</c> / <c>[Inject]</c>（单服务必需）生成属性调用：零数组分配、O(1) 代次校验内联快路径。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T __GetInjectedSingleRequired<T>()
    {
        var live = _live;
        if (live is not null
            && live.InjectedGen == ServiceProviderRegistry.Generation
            && live.InjectedCache is T hit)
        {
            if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                ReTrackInjected(live);
            return hit;
        }
        return ResolveInjectedSingleRequiredSlow<T>();
    }

    /// <summary>由 <c>@inject T?</c> / <c>[Inject]</c>（单服务可选）生成属性调用：支持 <c>null</c> 哨兵缓存的 O(1) 内联快路径。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T? __GetInjectedSingleOptional<T>()
    {
        var live = _live;
        if (live is not null && live.InjectedGen == ServiceProviderRegistry.Generation)
        {
            var cached = live.InjectedCache;
            if (cached is T hit)
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return hit;
            }
            if (ReferenceEquals(cached, NullSentinel<T>.Instance))
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return default;
            }
        }
        return ResolveInjectedSingleOptionalSlow<T>();
    }

    /// <summary>由 <c>[Inject]</c>（单服务可选可空值类型 <c>T?</c>）生成属性调用。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T? __GetInjectedSingleOptionalStruct<T>() where T : struct
    {
        var live = _live;
        if (live is not null && live.InjectedGen == ServiceProviderRegistry.Generation)
        {
            var cached = live.InjectedCache;
            if (cached is T hit)
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return hit;
            }
            if (ReferenceEquals(cached, NullSentinel<T>.Instance))
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return null;
            }
        }
        return ResolveInjectedSingleOptionalStructSlow<T>();
    }

    /// <summary>由 <c>@inject T</c> / <c>[Inject]</c>（多服务必需槽位）生成属性调用：O(1) 槽位数组内联快路径。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T __GetInjectedRequired<T>(int slot, int count)
    {
        var live = _live;
        if (live is not null
            && live.InjectedGen == ServiceProviderRegistry.Generation
            && live.InjectedCache is object?[] arr
            && (uint)slot < (uint)arr.Length
            && arr[slot] is T hit)
        {
            if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                ReTrackInjected(live);
            return hit;
        }
        return ResolveInjectedIndexedRequiredSlow<T>(slot, count);
    }

    /// <summary>由 <c>@inject T?</c> / <c>[Inject]</c>（多服务可选槽位）生成属性调用：支持 <c>null</c> 哨兵缓存的 O(1) 内联快路径。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T? __GetInjectedOptional<T>(int slot, int count)
    {
        var live = _live;
        if (live is not null
            && live.InjectedGen == ServiceProviderRegistry.Generation
            && live.InjectedCache is object?[] arr
            && (uint)slot < (uint)arr.Length)
        {
            var cached = arr[slot];
            if (cached is T hit)
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return hit;
            }
            if (ReferenceEquals(cached, NullSentinel<T>.Instance))
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return default;
            }
        }
        return ResolveInjectedIndexedOptionalSlow<T>(slot, count);
    }

    /// <summary>由 <c>[Inject]</c>（多服务可选可空值类型 <c>T?</c> 槽位）生成属性调用。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected T? __GetInjectedOptionalStruct<T>(int slot, int count) where T : struct
    {
        var live = _live;
        if (live is not null
            && live.InjectedGen == ServiceProviderRegistry.Generation
            && live.InjectedCache is object?[] arr
            && (uint)slot < (uint)arr.Length)
        {
            var cached = arr[slot];
            if (cached is T hit)
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return hit;
            }
            if (ReferenceEquals(cached, NullSentinel<T>.Instance))
            {
                if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
                    ReTrackInjected(live);
                return null;
            }
        }
        return ResolveInjectedIndexedOptionalStructSlow<T>(slot, count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T ResolveInjectedSingleRequiredSlow<T>()
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is T primaryHit)
            {
                ReTrackIfNeeded(live);
                return primaryHit;
            }
            if (ov.TryGet(typeof(T), out var found) && found is T hit)
            {
                ReTrackIfNeeded(live);
                return hit;
            }
            TryResolveServiceCore<T>(live, required: true, out var resolved);
            ov.Set(typeof(T), resolved!);
            return resolved;
        }
        TryResolveServiceCore<T>(live, required: true, out var value);
        if (live.InjectedCache is null)
            live.InjectedCache = value!;
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), value!);
            live.InjectedCache = overflow;
        }
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T? ResolveInjectedSingleOptionalSlow<T>()
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is T primaryHit)
            {
                ReTrackIfNeeded(live);
                return primaryHit;
            }
            if (ReferenceEquals(ov.Primary, NullSentinel<T>.Instance))
            {
                ReTrackIfNeeded(live);
                return default;
            }
            if (ov.TryGet(typeof(T), out var found))
            {
                ReTrackIfNeeded(live);
                return found is T hit ? hit : default;
            }
            bool ok = TryResolveServiceCore<T>(live, required: false, out var resolved);
            ov.Set(typeof(T), ok ? resolved! : NullSentinel<T>.Instance);
            return ok ? resolved : default;
        }
        bool has = TryResolveServiceCore<T>(live, required: false, out var value);
        object toStore = has ? value! : NullSentinel<T>.Instance;
        if (live.InjectedCache is null)
            live.InjectedCache = toStore;
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), toStore);
            live.InjectedCache = overflow;
        }
        return has ? value : default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T? ResolveInjectedSingleOptionalStructSlow<T>() where T : struct
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is T primaryHit)
            {
                ReTrackIfNeeded(live);
                return primaryHit;
            }
            if (ReferenceEquals(ov.Primary, NullSentinel<T>.Instance))
            {
                ReTrackIfNeeded(live);
                return null;
            }
            if (ov.TryGet(typeof(T), out var found))
            {
                ReTrackIfNeeded(live);
                return found is T hit ? hit : null;
            }
            bool ok = TryResolveServiceCore<T>(live, required: false, out var resolved);
            ov.Set(typeof(T), ok ? resolved : NullSentinel<T>.Instance);
            return ok ? resolved : null;
        }
        bool has = TryResolveServiceCore<T>(live, required: false, out var value);
        object toStore = has ? value : NullSentinel<T>.Instance;
        if (live.InjectedCache is null)
            live.InjectedCache = toStore;
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), toStore);
            live.InjectedCache = overflow;
        }
        return has ? value : null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T ResolveInjectedIndexedRequiredSlow<T>(int slot, int count)
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is object?[] pArr && (uint)slot < (uint)pArr.Length && pArr[slot] is T primaryHit)
            {
                ReTrackIfNeeded(live);
                return primaryHit;
            }
            if (ov.TryGet(typeof(T), out var found) && found is T hit)
            {
                ReTrackIfNeeded(live);
                return hit;
            }
            TryResolveServiceCore<T>(live, required: true, out var resolved);
            ov.Set(typeof(T), resolved!);
            return resolved;
        }
        TryResolveServiceCore<T>(live, required: true, out var value);
        if (live.InjectedCache is null)
        {
            var arr = new object?[count];
            arr[slot] = value!;
            live.InjectedCache = arr;
        }
        else if (live.InjectedCache is object?[] arr && (uint)slot < (uint)arr.Length && arr[slot] is null)
        {
            arr[slot] = value!;
        }
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), value!);
            live.InjectedCache = overflow;
        }
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T? ResolveInjectedIndexedOptionalSlow<T>(int slot, int count)
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is object?[] pArr && (uint)slot < (uint)pArr.Length)
            {
                var pc = pArr[slot];
                if (pc is T primaryHit)
                {
                    ReTrackIfNeeded(live);
                    return primaryHit;
                }
                if (ReferenceEquals(pc, NullSentinel<T>.Instance))
                {
                    ReTrackIfNeeded(live);
                    return default;
                }
            }
            if (ov.TryGet(typeof(T), out var found))
            {
                ReTrackIfNeeded(live);
                return found is T hit ? hit : default;
            }
            bool ok = TryResolveServiceCore<T>(live, required: false, out var resolved);
            ov.Set(typeof(T), ok ? resolved! : NullSentinel<T>.Instance);
            return ok ? resolved : default;
        }
        bool has = TryResolveServiceCore<T>(live, required: false, out var value);
        object toStore = has ? value! : NullSentinel<T>.Instance;
        if (live.InjectedCache is null)
        {
            var arr = new object?[count];
            arr[slot] = toStore;
            live.InjectedCache = arr;
        }
        else if (live.InjectedCache is object?[] arr && (uint)slot < (uint)arr.Length && arr[slot] is null)
        {
            arr[slot] = toStore;
        }
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), toStore);
            live.InjectedCache = overflow;
        }
        return has ? value : default;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    T? ResolveInjectedIndexedOptionalStructSlow<T>(int slot, int count) where T : struct
    {
        var live = PrepareInjectedLive<T>();
        if (live.InjectedCache is InjectedOverflow ov)
        {
            if (ov.Primary is object?[] pArr && (uint)slot < (uint)pArr.Length)
            {
                var pc = pArr[slot];
                if (pc is T primaryHit)
                {
                    ReTrackIfNeeded(live);
                    return primaryHit;
                }
                if (ReferenceEquals(pc, NullSentinel<T>.Instance))
                {
                    ReTrackIfNeeded(live);
                    return null;
                }
            }
            if (ov.TryGet(typeof(T), out var found))
            {
                ReTrackIfNeeded(live);
                return found is T hit ? hit : null;
            }
            bool ok = TryResolveServiceCore<T>(live, required: false, out var resolved);
            ov.Set(typeof(T), ok ? resolved : NullSentinel<T>.Instance);
            return ok ? resolved : null;
        }
        bool has = TryResolveServiceCore<T>(live, required: false, out var value);
        object toStore = has ? value : NullSentinel<T>.Instance;
        if (live.InjectedCache is null)
        {
            var arr = new object?[count];
            arr[slot] = toStore;
            live.InjectedCache = arr;
        }
        else if (live.InjectedCache is object?[] arr && (uint)slot < (uint)arr.Length && arr[slot] is null)
        {
            arr[slot] = toStore;
        }
        else
        {
            var overflow = new InjectedOverflow(live.InjectedCache);
            overflow.Set(typeof(T), toStore);
            live.InjectedCache = overflow;
        }
        return has ? value : null;
    }

    ComponentObserver PrepareInjectedLive<T>()
    {
        var live = _live;
        if (live is null || !live.Mounted)
            throw new InvalidOperationException(
                "Cannot access injected service '" + typeof(T).Name + "' on component '" + GetType().Name +
                "' before it is mounted (for example, inside its constructor). Access injected services in Build(), OnMount(), or event handlers.");

        int currentGen = ServiceProviderRegistry.Generation;
        if (live.InjectedGen != currentGen)
        {
            live.InjectedCache = null;
            live.InjectedTracked = null;
            live.InjectedTrackedBuildSeq = 0;
            live.InjectedGen = currentGen;
        }
        return live;
    }

    bool TryResolveServiceCore<T>(ComponentObserver live, bool required, out T value)
    {
        var root = live.Root;
        IServiceProvider? provider = null;
        if (root is not null && root._serviceBoundaryCount > 0)
        {
            for (Component? c = this; c is not null; c = c._parent)
            {
                if (c is IServiceProviderBoundary boundary)
                {
                    if (boundary.BoundaryCell is { } cell) AddInjectedTracked(live, cell);
                    if (boundary.CurrentServices is { } provided)
                    {
                        provider = provided;
                        break;
                    }
                }
            }
        }
        provider ??= root?.Host?._services ?? Application.Current?._services;

        if (provider is not null)
        {
            if (typeof(T) == typeof(IServiceProvider))
            {
                value = (T)(object)provider;
                return true;
            }
            var raw = provider.GetService(typeof(T));
            if (raw is T resolved)
            {
                value = resolved;
                return true;
            }
            if (raw is not null)
                throw new InvalidOperationException(
                    "The service registered for '" + typeof(T).FullName + "' has incompatible type '" + raw.GetType().FullName + "'.");
        }

        // 未命中 IServiceProvider 时，若组件树存在 Context.Provide<T> 则自动回落并登记响应式依赖
        if (root is null || root._contextProviderCount > 0)
        {
            for (var c = live.Parent; c is not null; c = c._parent)
            {
                if (c is ContextProvider<T> cp)
                {
                    AddInjectedTracked(live, cp.Cell);
                    var ctxVal = cp.Peek();
                    if (ctxVal is not null)
                    {
                        value = ctxVal;
                        return true;
                    }
                    break;
                }
            }
        }

        if (required)
        {
            if (provider is null)
                throw new InvalidOperationException(
                    "No IServiceProvider (or Context.Provide<" + typeof(T).Name + ">) is available to component '" + GetType().Name +
                    "' for injected service '" + typeof(T).FullName + "'. Wrap the subtree with ServiceProviderContext.Provide(...), " +
                    "attach a container to UIHost / Application, or start the app with UseServiceProvider(...) / UseHosting(...).");

            throw new InvalidOperationException(
                "No service for type '" + typeof(T).FullName + "' is registered in the IServiceProvider (or Context.Provide<" +
                typeof(T).Name + ">) available to component '" + GetType().Name + "'.");
        }

        value = default!;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void ReTrackIfNeeded(ComponentObserver live)
    {
        if (live.InBuild && live.InjectedTracked is not null && live.InjectedTrackedBuildSeq != live.BuildSeq)
            ReTrackInjected(live);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void ReTrackInjected(ComponentObserver live)
    {
        live.InjectedTrackedBuildSeq = live.BuildSeq;
        var rt = ReactiveRuntime.Current;
        if (rt.CurrentObserver is null) return;
        if (live.InjectedTracked is ReactiveCell single)
        {
            rt.Track(single);
        }
        else if (live.InjectedTracked is ReactiveCell[] many)
        {
            for (int i = 0; i < many.Length; i++) rt.Track(many[i]);
        }
    }

    static void AddInjectedTracked(ComponentObserver live, ReactiveCell cell)
    {
        if (live.InBuild)
        {
            var rt = ReactiveRuntime.Current;
            if (rt.CurrentObserver is not null) rt.Track(cell);
        }

        var existing = live.InjectedTracked;
        if (existing is null)
        {
            live.InjectedTracked = cell;
            return;
        }
        if (ReferenceEquals(existing, cell)) return;
        if (existing is ReactiveCell single)
        {
            live.InjectedTracked = new[] { single, cell };
            return;
        }
        if (existing is ReactiveCell[] many)
        {
            for (int i = 0; i < many.Length; i++)
                if (ReferenceEquals(many[i], cell)) return;
            var grown = new ReactiveCell[many.Length + 1];
            Array.Copy(many, grown, many.Length);
            grown[many.Length] = cell;
            live.InjectedTracked = grown;
        }
    }

    static class NullSentinel<T>
    {
        internal static readonly object Instance = new();
    }

    internal sealed class InjectedOverflow
    {
        public readonly object? Primary;
        (Type Type, object Value)[]? _entries;
        int _count;

        public InjectedOverflow(object? primary) => Primary = primary;

        public bool TryGet(Type serviceType, out object value)
        {
            var entries = _entries;
            if (entries is not null)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (ReferenceEquals(entries[i].Type, serviceType))
                    {
                        value = entries[i].Value;
                        return true;
                    }
                }
            }
            value = null!;
            return false;
        }

        public void Set(Type serviceType, object value)
        {
            var entries = _entries;
            if (entries is not null)
            {
                for (int i = 0; i < _count; i++)
                {
                    if (ReferenceEquals(entries[i].Type, serviceType))
                    {
                        entries[i].Value = value;
                        return;
                    }
                }
            }
            if (entries is null)
            {
                entries = new (Type, object)[4];
                _entries = entries;
            }
            else if (_count == entries.Length)
            {
                var grown = new (Type, object)[entries.Length * 2];
                Array.Copy(entries, grown, _count);
                entries = grown;
                _entries = entries;
            }
            entries[_count++] = (serviceType, value);
        }
    }

    // ------------------------------------------------------------ DevTools 组件诊断（零反射）

    /// <summary>向 DevTools <c>Components.getProps</c> 报告本组件当前的 Props 快照；由 <c>AwAUI.Generators</c> 自动生成。</summary>
    protected virtual void CollectDiagnosticProps(IList<ComponentDiagnosticEntry> entries) { }

    /// <summary>向 DevTools <c>Components.getState</c> 报告本组件当前的响应式状态快照；由 <c>AwAUI.Generators</c> 自动生成。</summary>
    protected virtual void CollectDiagnosticState(IList<ComponentDiagnosticEntry> entries) { }

    internal void InvokeCollectDiagnosticProps(IList<ComponentDiagnosticEntry> entries) => CollectDiagnosticProps(entries);

    internal void InvokeCollectDiagnosticState(IList<ComponentDiagnosticEntry> entries) => CollectDiagnosticState(entries);

    /// <summary>将诊断快照的值格式化为短预览文本（零反射、裁剪安全）。</summary>
    protected static string FormatDiagnosticValue<T>(T value)
    {
        if (value is null) return "null";
        if (value is string s) return "\"" + (s.Length > 120 ? s.Substring(0, 120) + "…" : s) + "\"";
        if (value is bool b) return b ? "true" : "false";
        if (value is Delegate) return "<delegate>";
        string text = value is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture) ?? ""
            : value.ToString() ?? "";
        return text.Length > 120 ? text.Substring(0, 120) + "…" : text;
    }

    // ------------------------------------------------------------ 运行时内部

    internal bool InvokePropsEqual(Component other) => PropsEqual(other);

    internal void InvokeAdoptProps(Component other) => AdoptProps(other);

    internal bool InvokeCanAdoptProps(Component other) => CanAdoptProps(other);

    internal void InvokeOnMount() => OnMount();

    internal void InvokeOnUnmount() => OnUnmount();

    internal void InvokeOnNavigatedTo(NavigationEventArgs args) => OnNavigatedTo(args);

    internal void InvokeOnNavigatedFrom(NavigationEventArgs args) => OnNavigatedFrom(args);

    internal void InvokeOnNavigatedBackTo(NavigationEventArgs args) => OnNavigatedBackTo(args);

    internal Task<bool> InvokeCanNavigateAway(NavigatingEventArgs args) => CanNavigateAway(args);

    internal Node InvokeBuild()
    {
        var live = EnsureLive();
        live.BuildSeq++;
        live.InBuild = true;
        live.EffectCursor = 0;
        try
        {
            if (HotReload.HotReloadFeature.IsEnabled
                && HotReload.HotReloadRegistry.TryGetBuildOverride(this, out var __awHrBuild))
            {
                return __awHrBuild!(this);
            }
            return Build();
        }
        finally
        {
            live.InBuild = false;
        }
    }

    /// <summary>Build 结束：成功时把本次未调用到的副作用槽标记为待清理；失败时丢弃本次登记。</summary>
    internal void EndBuild(bool succeeded)
    {
        var live = _live;
        var effects = live?.Effects;
        if (effects is null) return;
        if (!succeeded)
        {
            foreach (var s in effects)
            {
                s.Pending = null;
                s.PendingDeps = null;
            }
            return;
        }
        for (int i = live!.EffectCursor; i < effects.Count; i++) effects[i].Remove = true;
    }

    /// <summary>提交阶段：执行待执行的副作用（先清理后执行）。</summary>
    internal void RunPendingEffects(UIRoot root)
    {
        var effects = _live?.Effects;
        if (effects is null) return;
        for (int i = 0; i < effects.Count; i++)
        {
            var s = effects[i];
            if (s.Remove)
            {
                RunCleanup(s, root);
                effects.RemoveAt(i--);
                continue;
            }
            var pending = s.Pending;
            if (pending is null) continue;
            s.Pending = null;
            RunCleanup(s, root);
            s.Deps = s.PendingDeps ?? Array.Empty<object?>();
            s.PendingDeps = null;
            s.HasRun = true;
            try
            {
                s.Cleanup = pending();
            }
            catch (Exception ex)
            {
                root.ReportError(ex, this, ErrorPhase.Effect);
            }
        }
    }

    /// <summary>卸载：按声明顺序执行全部清理函数。</summary>
    internal void RunAllCleanups(UIRoot root)
    {
        var effects = _live?.Effects;
        if (effects is null) return;
        foreach (var s in effects) RunCleanup(s, root);
        effects.Clear();
    }

    void RunCleanup(EffectSlot s, UIRoot root)
    {
        var c = s.Cleanup;
        if (c is null) return;
        s.Cleanup = null;
        try
        {
            c();
        }
        catch (Exception ex)
        {
            root.ReportError(ex, this, ErrorPhase.Effect);
        }
    }

    internal void ReportStateWriteDuringBuild()
    {
        var live = EnsureLive();
        if (live.BuildWriteReported) return;
        live.BuildWriteReported = true;
        live.Root?.ReportDiagnostic(new UIDiagnostic(
            "AW1005", DiagnosticSeverity.Warning,
            "组件 " + GetType().Name + " 在 Build() 中写入了 State，这会导致循环重建。把写入移到事件处理器、OnMount 或副作用中。",
            this));
    }

    static bool DepsEqual(object?[]? a, object?[] b)
    {
        if (a is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!Equals(a[i], b[i])) return false;
        return true;
    }

    internal sealed class EffectSlot
    {
        public object?[]? Deps;
        public object?[]? PendingDeps;
        public Func<Action?>? Pending;
        public Action? Cleanup;
        public bool HasRun;
        public bool Remove;
    }

    public override string ToString() => GetType().Name;
}

/// <summary>组件的依赖观察者与存活运行时状态：挂载时分配一次（重新挂载可复用），令未挂载的 Props 载体保持极小体积。</summary>
internal sealed class ComponentObserver : ReactiveCell
{
    const byte FlagMounted = 1 << 0;
    const byte FlagUnmounting = 1 << 1;
    const byte FlagMountCalled = 1 << 2;
    const byte FlagQueued = 1 << 3;
    const byte FlagForceRebuild = 1 << 4;
    const byte FlagExtraBuildAllowed = 1 << 5;
    const byte FlagBuildWriteReported = 1 << 6;
    const byte FlagInBuild = 1 << 7;

    public readonly Component Component;
    public UIRoot? Root;
    public Fiber? Fiber;
    public Component? Parent;
    public IComponentRef? Ref;
    public List<Component.EffectSlot>? Effects;
    public ReactiveSlotCell?[]? StateSlots;
    public MotionSlotCell?[]? MotionSlots;
    public ReactiveCell?[]? ComputedSlots;
    public object? InjectedCache;
    public object? InjectedTracked;
    public long QueueSeq;
    public long BuiltFrame = -1;
    public long LayoutBuiltRound;
    public int Depth;
    public int EffectCursor;
    public int BuildSeq;
    public int InjectedTrackedBuildSeq;
    public int InjectedGen;
    byte _flags;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearInjected()
    {
        InjectedCache = null;
        InjectedTracked = null;
        InjectedTrackedBuildSeq = 0;
        InjectedGen = 0;
    }

    public ComponentObserver(Component component) => Component = component;

    public bool Mounted
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagMounted) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagMounted) : (byte)(_flags & ~FlagMounted);
    }

    public bool Unmounting
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagUnmounting) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagUnmounting) : (byte)(_flags & ~FlagUnmounting);
    }

    public bool MountCalled
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagMountCalled) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagMountCalled) : (byte)(_flags & ~FlagMountCalled);
    }

    public bool Queued
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagQueued) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagQueued) : (byte)(_flags & ~FlagQueued);
    }

    public bool ForceRebuild
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagForceRebuild) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagForceRebuild) : (byte)(_flags & ~FlagForceRebuild);
    }

    public bool ExtraBuildAllowed
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagExtraBuildAllowed) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagExtraBuildAllowed) : (byte)(_flags & ~FlagExtraBuildAllowed);
    }

    public bool BuildWriteReported
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagBuildWriteReported) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagBuildWriteReported) : (byte)(_flags & ~FlagBuildWriteReported);
    }

    public bool InBuild
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => (_flags & FlagInBuild) != 0;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set => _flags = value ? (byte)(_flags | FlagInBuild) : (byte)(_flags & ~FlagInBuild);
    }

    internal override bool IsLinked => true;

    internal override void Schedule() => Root?.ScheduleRebuild(Component);
}

/// <summary>手写 C# 组件树中绑定组件实例 <see cref="Ref{T}"/> 的链式扩展。</summary>
public static class ComponentRefExtensions
{
    /// <summary>将 <paramref name="target"/> 绑定到组件描述并返回自身，便于在对象初始化器后链式调用。</summary>
    public static TComponent WithRef<TComponent, TRef>(this TComponent component, Ref<TRef>? target)
        where TComponent : Component, TRef
        where TRef : class
    {
        Component.SetRef(component, target);
        return component;
    }

    /// <summary>将 <see cref="Ref{Component}"/>（或 <c>null</c>）绑定到组件描述并返回自身。</summary>
    public static TComponent WithRef<TComponent>(this TComponent component, Ref<Component>? target)
        where TComponent : Component
    {
        Component.SetRef(component, target);
        return component;
    }
}

/// <summary>上下文与响应式 Store 作用域提供。</summary>
public static class Context
{
    /// <summary>向 <paramref name="child"/> 子树提供类型为 <typeparamref name="T"/> 的值；值变化（按 <see cref="EqualityComparer{T}.Default"/>）时只重建读取它的组件。</summary>
    public static Node Provide<T>(T value, Node child) => new ContextProvider<T>(value, child);

    /// <summary>向 <paramref name="child"/> 子树提供由 <paramref name="factory"/> 托管的响应式 Store（卸载时自动释放）。</summary>
    public static Node ProvideStore<TStore>(Func<TStore> factory, Node child) where TStore : class =>
        new StoreProvider<TStore> { Factory = factory ?? throw new ArgumentNullException(nameof(factory)), Child = child ?? throw new ArgumentNullException(nameof(child)) };

    /// <summary>向 <paramref name="child"/> 子树提供自动无参创建的响应式 Store（卸载时自动释放）。</summary>
    public static Node ProvideStore<TStore>(Node child) where TStore : class, new() =>
        new StoreProvider<TStore> { Factory = static () => new TStore(), Child = child ?? throw new ArgumentNullException(nameof(child)) };

    /// <summary>向 <paramref name="child"/> 子树提供外部 Store 实例（可选随卸载释放）。</summary>
    public static Node ProvideStore<TStore>(TStore instance, Node child, bool disposeOnUnmount = false) where TStore : class =>
        new StoreProvider<TStore> { Instance = instance ?? throw new ArgumentNullException(nameof(instance)), DisposeOnUnmount = disposeOnUnmount, Child = child ?? throw new ArgumentNullException(nameof(child)) };
}

/// <summary>上下文提供者（<see cref="Context.Provide{T}"/> 产生）。值放在一个 State 中，读取者因此自动订阅。</summary>
internal sealed class ContextProvider<T> : Component, IContextProviderMarker
{
    readonly State<T> _cell;
    T _value;
    Node _child;

    public ContextProvider(T value, Node child)
    {
        _value = value;
        _child = child ?? throw new ArgumentNullException(nameof(child));
        _cell = new State<T>(value);
    }

    internal ReactiveCell Cell => _cell;

    internal T Peek() => _cell.Peek();

    internal T Read() => _cell.Value;

    protected override Node Build() => _child;

    protected override bool PropsEqual(Component other)
    {
        var o = (ContextProvider<T>)other;
        return EqualityComparer<T>.Default.Equals(_value, o._value) && ReferenceEquals(_child, o._child);
    }

    protected override void AdoptProps(Component other)
    {
        var o = (ContextProvider<T>)other;
        bool changed = !EqualityComparer<T>.Default.Equals(_value, o._value);
        _value = o._value;
        _child = o._child;
        _cell.Value = _value;
        if (changed) ServiceProviderRegistry.BumpGeneration();
    }
}
