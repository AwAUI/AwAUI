using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>组件注册的离开守卫委托；返回 false 可拦截本次离开。</summary>
public delegate ValueTask<bool> RouteLeaveGuardHandler(RouteLeaveContext context, CancellationToken cancellationToken);

/// <summary>路由变化前事件参数。</summary>
public sealed class RouterNavigatingEventArgs
{
    internal RouterNavigatingEventArgs(RouterNavigationKind kind, RouteSnapshot? from, RouteLocation targetLocation)
    {
        Kind = kind;
        From = from;
        TargetLocation = targetLocation;
    }

    public RouterNavigationKind Kind { get; }

    public RouteSnapshot? From { get; }

    public RouteLocation TargetLocation { get; }

    /// <summary>设为 true 可取消本次导航。</summary>
    public bool Cancel { get; set; }
}

/// <summary>路由导航完成事件参数。</summary>
public sealed class RouterNavigatedEventArgs
{
    internal RouterNavigatedEventArgs(RouterNavigationKind kind, RouteSnapshot? from, RouteSnapshot to, object? result = null)
    {
        Kind = kind;
        From = from;
        To = to;
        Result = result;
    }

    public RouterNavigationKind Kind { get; }

    public RouteSnapshot? From { get; }

    public RouteSnapshot To { get; }

    public object? Result { get; }
}

/// <summary>
/// AwAUI 统一路由器引擎：同时驱动配置式路由与文件式路由。
/// <para>
/// 当前路由状态通过 <see cref="State{T}"/> 暴露，任意组件在 <c>Build()</c> 中读取 <see cref="Current"/>、
/// <see cref="Location"/>、<see cref="IsActive(string, bool)"/> 或调用 <c>this.UseRoute()</c> 都会自动建立响应式依赖。
/// </para>
/// </summary>
public sealed class Router : IDisposable
{
    readonly List<RouteNode> _rootRoutes;
    readonly List<RouteGuardHandler> _globalGuards;
    readonly List<string> _deepLinkIgnoredHosts;
    readonly bool _caseSensitive;
    readonly int _maxRedirects;
    readonly Func<RouteContext, Component>? _defaultLoadingBuilder;
    readonly RouteErrorComponentFactory? _defaultErrorBuilder;
    readonly RouterHistory _history;
    readonly State<RouteSnapshot> _state;
    readonly List<RouteStackEntry> _rootStack = new();
    readonly Dictionary<string, BranchState> _shellBranches = new(StringComparer.Ordinal);
    readonly Dictionary<string, Component> _shellInstances = new(StringComparer.Ordinal);
    readonly Dictionary<Component, List<RouteLeaveGuardHandler>> _componentLeaveGuards = new();

    RouteMatcher _matcher;
    IDispatcher? _dispatcher;
    CancellationTokenSource? _activeNavCts;
    long _nextEntryKey;
    long _version;
    bool _initialized;
    bool _suppressHistoryEvent;
    bool _disposed;

    internal sealed class BranchState
    {
        public BranchState(StatefulShellRoute shell)
        {
            Shell = shell;
            Stacks = new List<RouteStackEntry>[shell.Branches.Count];
            for (int i = 0; i < Stacks.Length; i++)
                Stacks[i] = new List<RouteStackEntry>();
        }

        public StatefulShellRoute Shell { get; }

        public List<RouteStackEntry>[] Stacks { get; }

        public int ActiveIndex { get; set; }
    }

    internal Router(RouterConfig config, RouterHistory? history = null)
    {
        if (config is null) throw new ArgumentNullException(nameof(config));
        _rootRoutes = new List<RouteNode>(config.Routes);
        _globalGuards = new List<RouteGuardHandler>(config.GlobalGuards);
        _deepLinkIgnoredHosts = new List<string>(config.DeepLinkIgnoredHosts);
        _caseSensitive = config.CaseSensitive;
        _maxRedirects = config.MaxRedirects;
        _defaultLoadingBuilder = config.DefaultLoadingBuilder;
        _defaultErrorBuilder = config.DefaultErrorBuilder;
        InitialLocation = config.InitialLocation;
        _history = history ?? new MemoryRouterHistory(config.InitialLocation);
        _matcher = RouteMatcher.Compile(_rootRoutes, _caseSensitive);

        var initialSnapshot = new RouteSnapshot(
            version: 0,
            location: RouteLocation.Parse(config.InitialLocation),
            match: null,
            stack: Array.Empty<RouteStackEntry>(),
            isNavigating: false,
            isLoading: false,
            error: null,
            activeShellBranches: new Dictionary<string, int>(StringComparer.Ordinal));
        _state = new State<RouteSnapshot>(initialSnapshot);

        _history.ExternalLocationChanged += OnHistoryExternalLocationChanged;
    }

    /// <summary>快捷创建配置式路由器。</summary>
    public static Router Create(Action<RouterBuilder> configure, RouterHistory? history = null)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        var builder = new RouterBuilder();
        configure(builder);
        return builder.Build(history);
    }

    /// <summary>初始位置。</summary>
    public string InitialLocation { get; }

    /// <summary>关联的历史适配器。</summary>
    public RouterHistory History => _history;

    /// <summary>响应式路由状态源（可用于 <see cref="Computed{T}"/> 派生）。</summary>
    public State<RouteSnapshot> State => _state;

    /// <summary>当前路由快照（在 <c>Build()</c> 中读取会自动建立响应式订阅）。</summary>
    public RouteSnapshot Current => _state.Value;

    /// <summary>当前规范化位置（响应式）。</summary>
    public RouteLocation Location => _state.Value.Location;

    /// <summary>当前完整路径字符串（响应式）。</summary>
    public string FullPath => _state.Value.FullPath;

    /// <summary>当前是否可弹出上一页（响应式）。</summary>
    public bool CanPop => _state.Value.CanPop;

    /// <summary>当前是否可后退（栈可弹或历史可后退，响应式）。</summary>
    public bool CanGoBack => _state.Value.CanPop || _history.CanBack;

    /// <summary>导航开始前事件；可设置 <see cref="RouterNavigatingEventArgs.Cancel"/> 取消。</summary>
    public event Action<RouterNavigatingEventArgs>? Navigating;

    /// <summary>导航完成后事件。</summary>
    public event Action<RouterNavigatedEventArgs>? Navigated;

    /// <summary>平台返回请求事件；将 <see cref="BackRequestedEventArgs.Handled"/> 设为 true 可阻止默认返回。</summary>
    public event Action<BackRequestedEventArgs>? BackRequested;

    // ------------------------------------------------------------ 初始化与响应式辅助

    /// <summary>确保已完成首次初始路由解析。</summary>
    public Task<RouteNavigationResult> EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
            return Task.FromResult(new RouteNavigationResult(RouteNavigationStatus.Succeeded, _state.Peek().Location));
        return InitializeAsync(cancellationToken);
    }

    /// <summary>按历史适配器当前位置（或 <see cref="InitialLocation"/>）执行首次路由解析。</summary>
    public Task<RouteNavigationResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        _initialized = true;
        string start = string.IsNullOrWhiteSpace(_history.CurrentLocation) ? InitialLocation : _history.CurrentLocation;
        return NavigateCoreAsync(start, RouterNavigationKind.Initial, extra: null, pushCompletion: null, cancellationToken);
    }

    /// <summary>
    /// 判断给定路径是否与当前位置匹配（在 <c>Build()</c> 中调用会自动建立响应式订阅，适合 Tab/侧边栏高亮）。
    /// </summary>
    public bool IsActive(string path, bool exact = false)
    {
        string target = RouteLocation.Parse(path).Path;
        string current = _state.Value.Path;
        var cmp = _caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (exact) return string.Equals(current, target, cmp);
        if (target == "/") return string.Equals(current, "/", cmp);
        if (string.Equals(current, target, cmp)) return true;
        return current.Length > target.Length
            && current[target.Length] == '/'
            && string.Equals(current.Substring(0, target.Length), target, cmp);
    }

    /// <summary>判断给定路由名称是否为当前活跃路由（响应式）。</summary>
    public bool IsActiveName(string routeName) =>
        string.Equals(_state.Value.RouteName, routeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>根据命名路由反向生成完整路径。</summary>
    public string ResolveNamedLocation(
        string name,
        IReadOnlyDictionary<string, object?>? pathParams = null,
        IReadOnlyDictionary<string, object?>? queryParams = null,
        string? fragment = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Route name cannot be null or empty.", nameof(name));
        if (!_matcher.TryGetNamed(name, out var compiled))
            throw new RouterException($"Named route '{name}' is not registered.");
        return compiled.Pattern.Format(pathParams, queryParams, fragment);
    }

    /// <summary>测试路径匹配但不触发导航（适合 DeepLink 预检、权限校验与单元测试）。</summary>
    public RouteMatch? MatchLocation(string location)
    {
        var loc = RouteLocation.Parse(location);
        return _matcher.TryMatch(loc, out var compiled, out var parameters) && compiled is not null
            ? new RouteMatch(loc, compiled, parameters)
            : null;
    }

    // ------------------------------------------------------------ 声明式 URL 导航（Go / Replace）

    /// <summary>声明式跳转到目标位置（对齐路由树与外壳分支，并写入历史记录）。</summary>
    public Task<RouteNavigationResult> GoAsync(string location, object? extra = null, CancellationToken cancellationToken = default)
    {
        _initialized = true;
        return NavigateCoreAsync(location, RouterNavigationKind.Go, extra, pushCompletion: null, cancellationToken);
    }

    /// <summary>按路由名称声明式跳转（无需硬编码路径字符串）。</summary>
    public Task<RouteNavigationResult> GoNamedAsync(
        string name,
        IReadOnlyDictionary<string, object?>? pathParams = null,
        IReadOnlyDictionary<string, object?>? queryParams = null,
        string? fragment = null,
        object? extra = null,
        CancellationToken cancellationToken = default)
    {
        string url = ResolveNamedLocation(name, pathParams, queryParams, fragment);
        return GoAsync(url, extra, cancellationToken);
    }

    /// <summary>替换当前栈顶页面并同步替换当前历史记录。</summary>
    public Task<RouteNavigationResult> ReplaceAsync(string location, object? extra = null, CancellationToken cancellationToken = default)
    {
        _initialized = true;
        return NavigateCoreAsync(location, RouterNavigationKind.Replace, extra, pushCompletion: null, cancellationToken);
    }

    /// <summary>按路由名称替换当前页面。</summary>
    public Task<RouteNavigationResult> ReplaceNamedAsync(
        string name,
        IReadOnlyDictionary<string, object?>? pathParams = null,
        IReadOnlyDictionary<string, object?>? queryParams = null,
        string? fragment = null,
        object? extra = null,
        CancellationToken cancellationToken = default)
    {
        string url = ResolveNamedLocation(name, pathParams, queryParams, fragment);
        return ReplaceAsync(url, extra, cancellationToken);
    }

    // ------------------------------------------------------------ 栈式导航（Push / Pop / PopTo / PopToRoot / GoBack）

    /// <summary>压入新页面到导航栈，返回结果 Task；当目标页面调用 <see cref="Pop(object?)"/> 时完成。</summary>
    public Task<object?> PushAsync(string location, object? extra = null, CancellationToken cancellationToken = default)
    {
        _initialized = true;
        var resultTcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navTask = NavigateCoreAsync(location, RouterNavigationKind.Push, extra, resultTcs, cancellationToken);
        if (navTask.IsCompletedSuccessfully)
        {
            var navResult = navTask.Result;
            if (navResult.Succeeded) return resultTcs.Task;
            if (navResult.Exception is not null) return Task.FromException<object?>(navResult.Exception);
            if (navResult.WasCancelled) return Task.FromResult<object?>(null);
            return Task.FromException<object?>(new RouterException($"Navigation to '{location}' failed with status {navResult.Status}."));
        }
        return AwaitPushAsync(navTask, resultTcs, location);
    }

    static async Task<object?> AwaitPushAsync(Task<RouteNavigationResult> navTask, TaskCompletionSource<object?> resultTcs, string location)
    {
        var navResult = await navTask.ConfigureAwait(false);
        if (!navResult.Succeeded)
        {
            if (navResult.Exception is not null) throw navResult.Exception;
            if (navResult.WasCancelled) return null;
            throw new RouterException($"Navigation to '{location}' failed with status {navResult.Status}.");
        }
        return await resultTcs.Task.ConfigureAwait(false);
    }

    /// <summary>按路由名称压入页面并等待返回结果。</summary>
    public Task<object?> PushNamedAsync(
        string name,
        IReadOnlyDictionary<string, object?>? pathParams = null,
        IReadOnlyDictionary<string, object?>? queryParams = null,
        string? fragment = null,
        object? extra = null,
        CancellationToken cancellationToken = default)
    {
        string url = ResolveNamedLocation(name, pathParams, queryParams, fragment);
        return PushAsync(url, extra, cancellationToken);
    }

    /// <summary>压入页面并等待强类型结果。</summary>
    public async Task<TResult?> PushAsync<TResult>(string location, object? extra = null, CancellationToken cancellationToken = default)
    {
        var raw = await PushAsync(location, extra, cancellationToken).ConfigureAwait(false);
        return raw is TResult typed ? typed : default;
    }

    /// <summary>
    /// 显式弹出当前栈顶页面并向调用方回传 <paramref name="result"/>。
    /// 本方法是页面主动提交关闭，不触发离开守卫；用户返回请使用 <see cref="GoBackAsync"/>。
    /// </summary>
    public bool Pop(object? result = null)
    {
        VerifyAccess();
        var stack = GetActiveStack();
        if (stack.Count <= 1) return false;

        var fromSnapshot = _state.Peek();
        var source = stack[stack.Count - 1];
        var target = stack[stack.Count - 2];

        var navArgs = new RouterNavigatingEventArgs(RouterNavigationKind.Pop, fromSnapshot, target.Match.Location);
        Navigating?.Invoke(navArgs);
        if (navArgs.Cancel) return false;

        LeaveEntry(source, target, RouterNavigationKind.Pop, result);
        stack.RemoveAt(stack.Count - 1);
        DestroyEntry(source, result, completeWithResult: true);

        target.LifecycleState = NavigationLifecycleState.Active;
        ReturnToEntry(target, source, RouterNavigationKind.Pop, result);

        SyncHistoryReplace(target.FullPath);
        CommitSnapshot(target, isNavigating: false, error: null);
        Navigated?.Invoke(new RouterNavigatedEventArgs(RouterNavigationKind.Pop, fromSnapshot, _state.Peek(), result));
        return true;
    }

    /// <summary>请求返回上一页（会询问当前栈顶页面的离开守卫）；若栈顶不可弹则尝试历史后退。</summary>
    public async Task<bool> GoBackAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        var stack = GetActiveStack();
        if (stack.Count > 1)
        {
            var fromSnapshot = _state.Peek();
            var source = stack[stack.Count - 1];
            var target = stack[stack.Count - 2];

            var navArgs = new RouterNavigatingEventArgs(RouterNavigationKind.Back, fromSnapshot, target.Match.Location);
            Navigating?.Invoke(navArgs);
            if (navArgs.Cancel) return false;

            if (!await RunLeaveGuardsAsync(source, fromSnapshot, target.Match.Location, RouterNavigationKind.Back, cancellationToken).ConfigureAwait(false))
                return false;

            LeaveEntry(source, target, RouterNavigationKind.Back, null);
            stack.RemoveAt(stack.Count - 1);
            DestroyEntry(source, null, completeWithResult: true);

            target.LifecycleState = NavigationLifecycleState.Active;
            ReturnToEntry(target, source, RouterNavigationKind.Back, null);

            SyncHistoryReplace(target.FullPath);
            CommitSnapshot(target, isNavigating: false, error: null);
            Navigated?.Invoke(new RouterNavigatedEventArgs(RouterNavigationKind.Back, fromSnapshot, _state.Peek(), null));
            return true;
        }

        if (_history.CanBack)
        {
            _suppressHistoryEvent = true;
            try
            {
                if (!_history.Back()) return false;
            }
            finally
            {
                _suppressHistoryEvent = false;
            }
            var res = await NavigateCoreAsync(_history.CurrentLocation, RouterNavigationKind.Back, null, null, cancellationToken).ConfigureAwait(false);
            return res.Succeeded;
        }

        return false;
    }

    /// <summary>弹出栈顶直到命中指定路由名或路径的条目（含离开守卫校验）。</summary>
    public async Task<bool> PopToAsync(string routeNameOrPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(routeNameOrPath)) throw new ArgumentException("Target cannot be null or empty.", nameof(routeNameOrPath));
        VerifyAccess();
        var stack = GetActiveStack();
        if (stack.Count <= 1) return false;

        string normalizedPath = RouteLocation.Parse(routeNameOrPath).Path;
        int targetIndex = -1;
        for (int i = stack.Count - 2; i >= 0; i--)
        {
            var e = stack[i];
            if (string.Equals(e.RouteName, routeNameOrPath, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.Match.Location.Path, normalizedPath, _caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
            {
                targetIndex = i;
                break;
            }
        }
        if (targetIndex < 0) return false;

        return await PopToIndexAsync(stack, targetIndex, RouterNavigationKind.PopTo, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>弹出到当前活动栈的根页面（含离开守卫校验）。</summary>
    public Task<bool> PopToRootAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        var stack = GetActiveStack();
        if (stack.Count <= 1) return Task.FromResult(false);
        return PopToIndexAsync(stack, 0, RouterNavigationKind.PopToRoot, cancellationToken);
    }

    async Task<bool> PopToIndexAsync(List<RouteStackEntry> stack, int targetIndex, RouterNavigationKind kind, CancellationToken cancellationToken)
    {
        var fromSnapshot = _state.Peek();
        var source = stack[stack.Count - 1];
        var target = stack[targetIndex];

        var navArgs = new RouterNavigatingEventArgs(kind, fromSnapshot, target.Match.Location);
        Navigating?.Invoke(navArgs);
        if (navArgs.Cancel) return false;

        if (!await RunLeaveGuardsAsync(source, fromSnapshot, target.Match.Location, kind, cancellationToken).ConfigureAwait(false))
            return false;

        LeaveEntry(source, target, kind, null);
        for (int i = stack.Count - 1; i > targetIndex; i--)
        {
            var removed = stack[i];
            stack.RemoveAt(i);
            DestroyEntry(removed, null, completeWithResult: false);
        }

        target.LifecycleState = NavigationLifecycleState.Active;
        ReturnToEntry(target, source, kind, null);

        SyncHistoryReplace(target.FullPath);
        CommitSnapshot(target, isNavigating: false, error: null);
        Navigated?.Invoke(new RouterNavigatedEventArgs(kind, fromSnapshot, _state.Peek(), null));
        return true;
    }

    // ------------------------------------------------------------ StatefulShell 分支切换

    /// <summary>切换指定 <see cref="StatefulShellRoute"/> 的激活分支；首次访问分支时导航到该分支初始路由，已访问则直接恢复原状态。</summary>
    public Task<RouteNavigationResult> GoBranchAsync(string shellId, int branchIndex, bool resetToInitial = false, CancellationToken cancellationToken = default)
    {
        var shell = FindStatefulShell(shellId) ?? throw new RouterException($"StatefulShellRoute '{shellId}' was not found.");
        if ((uint)branchIndex >= (uint)shell.Branches.Count)
            throw new ArgumentOutOfRangeException(nameof(branchIndex));

        if (!_shellBranches.TryGetValue(shell.Id, out var branchState))
        {
            branchState = new BranchState(shell);
            _shellBranches[shell.Id] = branchState;
        }

        var targetStack = branchState.Stacks[branchIndex];
        if (!resetToInitial && targetStack.Count > 0)
        {
            var top = targetStack[targetStack.Count - 1];
            return GoAsync(top.FullPath, cancellationToken: cancellationToken);
        }

        var branch = shell.Branches[branchIndex];
        string? initial = branch.InitialLocation ?? FindFirstBranchPath(shell, branchIndex);
        if (string.IsNullOrEmpty(initial))
            throw new RouterException($"Branch {branchIndex} of StatefulShellRoute '{shellId}' has no InitialLocation or static page route.");
        return GoAsync(initial!, cancellationToken: cancellationToken);
    }

    StatefulShellRoute? FindStatefulShell(string shellId)
    {
        for (int i = 0; i < _matcher.AllRoutes.Count; i++)
        {
            var chain = _matcher.AllRoutes[i].Chain;
            for (int c = 0; c < chain.Count; c++)
                if (chain[c] is StatefulShellRoute ss && string.Equals(ss.Id, shellId, StringComparison.Ordinal))
                    return ss;
        }
        return null;
    }

    string? FindFirstBranchPath(StatefulShellRoute shell, int branchIndex)
    {
        for (int i = 0; i < _matcher.AllRoutes.Count; i++)
        {
            var r = _matcher.AllRoutes[i];
            if (r.IsFallback) continue;
            for (int b = 0; b < r.BranchBindings.Count; b++)
                if (ReferenceEquals(r.BranchBindings[b].Shell, shell) && r.BranchBindings[b].BranchIndex == branchIndex)
                    return r.Pattern.Template;
        }
        return null;
    }

    // ------------------------------------------------------------ DeepLink 与平台返回键

    /// <summary>处理外部 DeepLink URI（支持自定义协议如 <c>myapp://open/users/42?tab=info</c> 及 HTTP(S) 链接）。</summary>
    public Task<RouteNavigationResult> HandleDeepLinkAsync(Uri uri, bool? treatHostAsSegment = null, CancellationToken cancellationToken = default)
    {
        var loc = RouteLocation.FromDeepLink(uri, treatHostAsSegment, _deepLinkIgnoredHosts);
        _initialized = true;
        return NavigateCoreAsync(loc.FullPath, RouterNavigationKind.DeepLink, extra: null, pushCompletion: null, cancellationToken);
    }

    /// <summary>处理一次平台返回请求（先触发 <see cref="BackRequested"/> 供应用拦截，否则执行 <see cref="GoBackAsync"/>）。</summary>
    public Task<bool> OnBackRequestedAsync(CancellationToken cancellationToken = default)
    {
        VerifyAccess();
        var args = new BackRequestedEventArgs();
        BackRequested?.Invoke(args);
        if (args.Handled) return Task.FromResult(true);
        return GoBackAsync(cancellationToken);
    }

    // ------------------------------------------------------------ 运行时动态增删路由与守卫

    /// <summary>在运行时动态追加路由节点并立即重建匹配索引（适合插件化与 RBAC 动态路由）。</summary>
    public void AddRoutes(Action<RouterBuilder> configure)
    {
        if (configure is null) throw new ArgumentNullException(nameof(configure));
        var temp = new RouterBuilder();
        configure(temp);
        _rootRoutes.AddRange(temp.BuildChildren());
        _matcher = RouteMatcher.Compile(_rootRoutes, _caseSensitive);
    }

    /// <summary>按路由名或 ID 动态移除路由节点并重建匹配索引。</summary>
    public bool RemoveRoute(string nameOrId)
    {
        if (string.IsNullOrWhiteSpace(nameOrId)) return false;
        bool removed = RemoveFromList(_rootRoutes, nameOrId);
        if (removed) _matcher = RouteMatcher.Compile(_rootRoutes, _caseSensitive);
        return removed;
    }

    static bool RemoveFromList(List<RouteNode> list, string nameOrId)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var node = list[i];
            if (string.Equals(node.Name, nameOrId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(node.Id, nameOrId, StringComparison.Ordinal))
            {
                list.RemoveAt(i);
                return true;
            }
        }
        return false;
    }

    /// <summary>添加全局进入守卫。</summary>
    public void AddGlobalGuard(RouteGuardHandler guard) => _globalGuards.Add(guard ?? throw new ArgumentNullException(nameof(guard)));

    /// <summary>为指定组件注册离开守卫；返回注销句柄（组件卸载时也会自动清理）。</summary>
    public IDisposable RegisterLeaveGuard(Component owner, RouteLeaveGuardHandler guard)
    {
        if (owner is null) throw new ArgumentNullException(nameof(owner));
        if (guard is null) throw new ArgumentNullException(nameof(guard));
        if (!_componentLeaveGuards.TryGetValue(owner, out var list))
        {
            list = new List<RouteLeaveGuardHandler>(1);
            _componentLeaveGuards[owner] = list;
        }
        list.Add(guard);
        return new LeaveGuardSubscription(this, owner, guard);
    }

    sealed class LeaveGuardSubscription : IDisposable
    {
        readonly Router _router;
        readonly Component _owner;
        readonly RouteLeaveGuardHandler _guard;
        bool _disposed;

        public LeaveGuardSubscription(Router router, Component owner, RouteLeaveGuardHandler guard)
        {
            _router = router;
            _owner = owner;
            _guard = guard;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_router._componentLeaveGuards.TryGetValue(_owner, out var list))
            {
                list.Remove(_guard);
                if (list.Count == 0) _router._componentLeaveGuards.Remove(_owner);
            }
        }
    }

    // ------------------------------------------------------------ 核心导航管线

    async Task<RouteNavigationResult> NavigateCoreAsync(
        string rawLocation,
        RouterNavigationKind kind,
        object? extra,
        TaskCompletionSource<object?>? pushCompletion,
        CancellationToken externalCt)
    {
        VerifyAccess();

        // 取消前一次尚未完成的异步导航/懒加载（最新导航优先）；每次调用在 finally 自行释放自己的 CTS
        var previousCts = _activeNavCts;
        using var navCts = externalCt.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCt)
            : new CancellationTokenSource();
        _activeNavCts = navCts;
        previousCts?.Cancel();
        var ct = navCts.Token;

        try
        {
            return await NavigatePipelineAsync(rawLocation, kind, extra, pushCompletion, ct).ConfigureAwait(false);
        }
        finally
        {
            if (ReferenceEquals(_activeNavCts, navCts))
                _activeNavCts = null;
        }
    }

    async Task<RouteNavigationResult> NavigatePipelineAsync(
        string rawLocation,
        RouterNavigationKind kind,
        object? extra,
        TaskCompletionSource<object?>? pushCompletion,
        CancellationToken ct)
    {

        var fromSnapshot = _initialized && _state.Peek().Match is not null ? _state.Peek() : null;
        var currentLocation = RouteLocation.Parse(rawLocation);

        var navigatingArgs = new RouterNavigatingEventArgs(kind, fromSnapshot, currentLocation);
        Navigating?.Invoke(navigatingArgs);
        if (navigatingArgs.Cancel)
            return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation);

        // 1. 离开守卫（首次初始化与 Push 不卸载当前页，因此仅在 Go/Replace/Back/DeepLink/ExternalHistory 检查）
        var currentEntry = fromSnapshot?.CurrentEntry;
        if (currentEntry is not null && kind is RouterNavigationKind.Go or RouterNavigationKind.Replace or RouterNavigationKind.Back or RouterNavigationKind.DeepLink or RouterNavigationKind.ExternalHistory)
        {
            bool canLeave = await RunLeaveGuardsAsync(currentEntry, fromSnapshot!, currentLocation, kind, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || !canLeave)
                return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation);
        }

        // 2. 匹配 + 重定向 + 进入守卫循环（含死循环防护）
        int redirectCount = 0;
        bool permanentRedirectSeen = false;
        RouteMatch? finalMatch = null;
        Exception? guardError = null;

        while (true)
        {
            if (!_matcher.TryMatch(currentLocation, out var compiled, out var parameters) || compiled is null)
                return new RouteNavigationResult(RouteNavigationStatus.NotFound, currentLocation, redirectCount);

            var candidate = new RouteMatch(currentLocation, compiled, parameters);
            var guardContext = new RouteGuardContext(this, fromSnapshot, candidate, redirectCount > 0 ? RouterNavigationKind.Redirect : kind, extra);

            // 2a. 路由级纯重定向或页面重定向
            if (compiled.Leaf is RedirectRoute redirectRoute)
            {
                string? target = await redirectRoute.TargetResolver(guardContext, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                    return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation, redirectCount);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    if (++redirectCount > _maxRedirects)
                        throw new RouterException($"Exceeded maximum redirect limit ({_maxRedirects}) while navigating to '{rawLocation}'.");
                    permanentRedirectSeen |= redirectRoute.Permanent;
                    currentLocation = RouteLocation.Parse(target!);
                    continue;
                }
            }
            else if (compiled.Leaf is PageRoute pageRoute && pageRoute.Redirect is not null)
            {
                string? target = await pageRoute.Redirect(guardContext, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested)
                    return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation, redirectCount);
                if (!string.IsNullOrWhiteSpace(target))
                {
                    if (++redirectCount > _maxRedirects)
                        throw new RouterException($"Exceeded maximum redirect limit ({_maxRedirects}) while navigating to '{rawLocation}'.");
                    permanentRedirectSeen |= pageRoute.PermanentRedirect;
                    currentLocation = RouteLocation.Parse(target!);
                    continue;
                }
            }

            // 2b. 全局守卫 → 祖先壳守卫 → 目标路由守卫
            var guardDecision = await RunEnterGuardsAsync(compiled, guardContext, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation, redirectCount);

            switch (guardDecision)
            {
                case AllowGuardResult:
                    finalMatch = candidate;
                    break;
                case CancelGuardResult:
                    return new RouteNavigationResult(RouteNavigationStatus.Cancelled, currentLocation, redirectCount);
                case RedirectGuardResult redir:
                    if (++redirectCount > _maxRedirects)
                        throw new RouterException($"Exceeded maximum redirect limit ({_maxRedirects}) while navigating to '{rawLocation}'.");
                    permanentRedirectSeen |= redir.Permanent;
                    currentLocation = RouteLocation.Parse(redir.TargetLocation);
                    continue;
                case ErrorGuardResult err:
                    finalMatch = candidate;
                    guardError = err.Exception;
                    break;
            }
            break;
        }

        if (finalMatch is null)
            return new RouteNavigationResult(RouteNavigationStatus.NotFound, currentLocation, redirectCount);

        // 3. 应用到目标栈（支持根栈与 StatefulShellBranch 独立栈）
        var targetStack = ResolveTargetStack(finalMatch);
        var previousActive = currentEntry;

        // 同路由仅参数/查询变化且允许复用实例时，就地更新并回调 OnRouteUpdate
        if (guardError is null
            && kind is RouterNavigationKind.Go or RouterNavigationKind.Replace or RouterNavigationKind.DeepLink or RouterNavigationKind.ExternalHistory
            && targetStack.Count > 0
            && targetStack[targetStack.Count - 1] is { } existingTop
            && existingTop.Match.Compiled.Leaf is PageRoute existingPage
            && ReferenceEquals(existingPage, finalMatch.Compiled.Leaf)
            && existingPage.ReuseOnParamChange
            && !existingTop.IsLoading
            && existingTop.Error is null
            && existingTop.LeafInstance is not null)
        {
            existingTop.Match = finalMatch;
            existingTop.Extra = extra;
            var updateCtx = new RouteContext(this, finalMatch, extra);
            if (existingTop.LeafInstance is RouteComponent rc) rc.InvokeOnRouteUpdate(updateCtx);
            existingTop.LeafInstance.InvokeOnNavigatedTo(MakeNavArgs(kind, existingTop, existingTop, extra));

            SyncHistory(finalMatch.Location.FullPath, kind, permanentRedirectSeen);
            CommitSnapshot(existingTop, isNavigating: false, error: null);
            Navigated?.Invoke(new RouterNavigatedEventArgs(kind, fromSnapshot, _state.Peek()));
            return new RouteNavigationResult(RouteNavigationStatus.Succeeded, finalMatch.Location, redirectCount);
        }

        // 4. 创建或异步懒加载页面组件
        var routeCtx = new RouteContext(this, finalMatch, extra);
        var leaf = finalMatch.Compiled.Leaf;
        bool isAsyncLazy = guardError is null && ((leaf is PageRoute pr && pr.AsyncFactory is not null) || (leaf is FallbackRoute fb && fb.AsyncFactory is not null));

        var entry = new RouteStackEntry(++_nextEntryKey, finalMatch, extra, isLoading: isAsyncLazy, error: guardError, resultCompletion: pushCompletion);

        if (guardError is null && !isAsyncLazy)
        {
            try
            {
                entry.LeafInstance = CreateSyncComponent(leaf, routeCtx);
                entry.LeafInstance.Key = entry.Key;
            }
            catch (Exception ex)
            {
                entry.Error = ex;
            }
        }

        ApplyStackMutation(targetStack, previousActive, entry, kind);
        SyncHistory(finalMatch.Location.FullPath, kind, permanentRedirectSeen);
        CommitSnapshot(entry, isNavigating: isAsyncLazy, error: entry.Error);

        // 若是异步懒加载，立即先渲染 Loading 占位，再等待工厂完成后提交真实页面
        if (isAsyncLazy)
        {
            try
            {
                Component loaded = leaf switch
                {
                    PageRoute lazyPage => await lazyPage.AsyncFactory!(routeCtx, ct).ConfigureAwait(false),
                    FallbackRoute lazyFb => await lazyFb.AsyncFactory!(routeCtx, ct).ConfigureAwait(false),
                    _ => throw new RouterException($"Route '{leaf.Id}' cannot produce a page component."),
                };
                if (ct.IsCancellationRequested || entry.LifecycleState == NavigationLifecycleState.Destroyed)
                {
                    if (loaded is IDisposable d) d.Dispose();
                    return new RouteNavigationResult(RouteNavigationStatus.Cancelled, finalMatch.Location, redirectCount);
                }

                loaded.Key = entry.Key;
                entry.LeafInstance = loaded;
                entry.IsLoading = false;
                entry.Error = null;
                EnterEntry(entry, previousActive, kind, extra);
                CommitSnapshot(entry, isNavigating: false, error: null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new RouteNavigationResult(RouteNavigationStatus.Cancelled, finalMatch.Location, redirectCount);
            }
            catch (Exception ex)
            {
                entry.IsLoading = false;
                entry.Error = ex;
                CommitSnapshot(entry, isNavigating: false, error: ex);
                Navigated?.Invoke(new RouterNavigatedEventArgs(kind, fromSnapshot, _state.Peek()));
                return new RouteNavigationResult(RouteNavigationStatus.Error, finalMatch.Location, redirectCount, ex);
            }
        }
        else if (entry.Error is null)
        {
            EnterEntry(entry, previousActive, kind, extra);
        }

        Navigated?.Invoke(new RouterNavigatedEventArgs(kind, fromSnapshot, _state.Peek()));
        return entry.Error is null
            ? new RouteNavigationResult(RouteNavigationStatus.Succeeded, finalMatch.Location, redirectCount)
            : new RouteNavigationResult(RouteNavigationStatus.Error, finalMatch.Location, redirectCount, entry.Error);
    }

    Component CreateSyncComponent(RouteNode leaf, RouteContext context)
    {
        Component? created = leaf switch
        {
            PageRoute p when p.SyncFactory is not null => p.SyncFactory(context),
            FallbackRoute fb when fb.SyncFactory is not null => fb.SyncFactory(context),
            _ => throw new RouterException($"Route '{leaf.Id}' has no component factory."),
        };
        if (created is null)
            throw new RouterException($"Component factory for route '{leaf.Id}' returned null.");
        return created;
    }

    async ValueTask<GuardResult> RunEnterGuardsAsync(CompiledRoute compiled, RouteGuardContext context, CancellationToken ct)
    {
        for (int i = 0; i < _globalGuards.Count; i++)
        {
            var res = await _globalGuards[i](context, ct).ConfigureAwait(false);
            if (res is not AllowGuardResult) return res;
        }
        for (int i = 0; i < compiled.ChainGuards.Count; i++)
        {
            var res = await compiled.ChainGuards[i](context, ct).ConfigureAwait(false);
            if (res is not AllowGuardResult) return res;
        }
        return GuardResult.Allow();
    }

    async ValueTask<bool> RunLeaveGuardsAsync(
        RouteStackEntry source,
        RouteSnapshot fromSnapshot,
        RouteLocation targetLocation,
        RouterNavigationKind kind,
        CancellationToken ct)
    {
        var leaveCtx = new RouteLeaveContext(this, fromSnapshot, targetLocation, kind);

        if (source.LeafInstance is { } page)
        {
            if (_componentLeaveGuards.TryGetValue(page, out var registered))
            {
                var copy = registered.ToArray();
                for (int i = 0; i < copy.Length; i++)
                    if (!await copy[i](leaveCtx, ct).ConfigureAwait(false))
                        return false;
            }

            if (page is RouteComponent rc)
            {
                if (!await rc.InvokeCanLeaveRouteAsync(leaveCtx).ConfigureAwait(false))
                    return false;
            }

            // 兼容 AwAUI.UI.Component.CanNavigateAway
            var navArgs = new NavigatingEventArgs(ToUiNavKind(kind), null, null, targetLocation.FullPath, null);
            if (!await page.InvokeCanNavigateAway(navArgs).ConfigureAwait(false))
                return false;
        }

        return true;
    }

    List<RouteStackEntry> ResolveTargetStack(RouteMatch match)
    {
        var bindings = match.Compiled.BranchBindings;
        if (bindings.Count == 0) return _rootStack;

        var innermost = bindings[bindings.Count - 1];
        if (!_shellBranches.TryGetValue(innermost.Shell.Id, out var state))
        {
            state = new BranchState(innermost.Shell);
            _shellBranches[innermost.Shell.Id] = state;
        }
        state.ActiveIndex = innermost.BranchIndex;
        return state.Stacks[innermost.BranchIndex];
    }

    List<RouteStackEntry> GetActiveStack()
    {
        var current = _state.Peek().Match;
        if (current is not null && current.Compiled.BranchBindings.Count > 0)
        {
            var binding = current.Compiled.BranchBindings[current.Compiled.BranchBindings.Count - 1];
            if (_shellBranches.TryGetValue(binding.Shell.Id, out var state))
                return state.Stacks[state.ActiveIndex];
        }
        return _rootStack;
    }

    void ApplyStackMutation(List<RouteStackEntry> targetStack, RouteStackEntry? previousActive, RouteStackEntry nextEntry, RouterNavigationKind kind)
    {
        if (previousActive is not null && !ReferenceEquals(previousActive, nextEntry))
            LeaveEntry(previousActive, nextEntry, kind, null);

        if (kind == RouterNavigationKind.Push)
        {
            targetStack.Add(nextEntry);
        }
        else if (kind == RouterNavigationKind.Replace)
        {
            if (targetStack.Count > 0)
            {
                var replaced = targetStack[targetStack.Count - 1];
                targetStack.RemoveAt(targetStack.Count - 1);
                DestroyEntry(replaced, null, completeWithResult: false);
            }
            targetStack.Add(nextEntry);
        }
        else
        {
            // Go / Initial / DeepLink / ExternalHistory：仅销毁目标栈内不再保留的旧条目，其他 StatefulShell 分支栈保持完整状态
            for (int i = targetStack.Count - 1; i >= 0; i--)
            {
                var old = targetStack[i];
                targetStack.RemoveAt(i);
                DestroyEntry(old, null, completeWithResult: false);
            }
            targetStack.Add(nextEntry);
        }

        nextEntry.LifecycleState = NavigationLifecycleState.Active;
    }

    void EnterEntry(RouteStackEntry entry, RouteStackEntry? previous, RouterNavigationKind kind, object? extra)
    {
        if (entry.LeafInstance is null) return;
        var ctx = new RouteContext(this, entry.Match, extra);
        if (entry.LeafInstance is RouteComponent rc) rc.InvokeOnRouteEnter(ctx);
        entry.LeafInstance.InvokeOnNavigatedTo(MakeNavArgs(kind, previous, entry, extra));
    }

    void LeaveEntry(RouteStackEntry source, RouteStackEntry? target, RouterNavigationKind kind, object? result)
    {
        source.LifecycleState = NavigationLifecycleState.Backgrounded;
        if (source.LeafInstance is null) return;
        var leaveCtx = new RouteLeaveContext(this, _state.Peek(), target?.Match.Location, kind);
        if (source.LeafInstance is RouteComponent rc) rc.InvokeOnRouteLeave(leaveCtx);
        source.LeafInstance.InvokeOnNavigatedFrom(MakeNavArgs(kind, source, target, null, result));
    }

    void ReturnToEntry(RouteStackEntry target, RouteStackEntry source, RouterNavigationKind kind, object? result)
    {
        if (target.LeafInstance is null) return;
        var ctx = new RouteContext(this, target.Match, target.Extra);
        if (target.LeafInstance is RouteComponent rc) rc.InvokeOnRouteReturn(ctx, result);
        target.LeafInstance.InvokeOnNavigatedBackTo(MakeNavArgs(kind, source, target, target.Extra, result));
    }

    void DestroyEntry(RouteStackEntry entry, object? result, bool completeWithResult)
    {
        entry.LifecycleState = NavigationLifecycleState.Destroyed;
        if (entry.LeafInstance is not null)
            _componentLeaveGuards.Remove(entry.LeafInstance);
        if (completeWithResult) entry.ResultCompletion.TrySetResult(result);
        else entry.ResultCompletion.TrySetCanceled();
    }

    void CommitSnapshot(RouteStackEntry activeEntry, bool isNavigating, Exception? error)
    {
        var activeStack = ResolveTargetStack(activeEntry.Match);
        var branchSnapshot = new Dictionary<string, int>(_shellBranches.Count, StringComparer.Ordinal);
        foreach (var kv in _shellBranches)
            branchSnapshot[kv.Key] = kv.Value.ActiveIndex;

        var snapshot = new RouteSnapshot(
            ++_version,
            activeEntry.Match.Location,
            activeEntry.Match,
            activeStack.ToArray(),
            isNavigating,
            activeEntry.IsLoading,
            error,
            branchSnapshot);

        if (_dispatcher is null || _dispatcher.CheckAccess())
            _state.Value = snapshot;
        else
            _dispatcher.Post(() => _state.Value = snapshot);
    }

    void SyncHistory(string fullPath, RouterNavigationKind kind, bool permanentRedirect)
    {
        if (kind == RouterNavigationKind.ExternalHistory) return;
        _suppressHistoryEvent = true;
        try
        {
            if (kind is RouterNavigationKind.Initial or RouterNavigationKind.Replace || permanentRedirect)
                _history.Replace(fullPath);
            else if (!string.Equals(_history.CurrentLocation, fullPath, StringComparison.Ordinal))
                _history.Push(fullPath);
        }
        finally
        {
            _suppressHistoryEvent = false;
        }
    }

    void SyncHistoryReplace(string fullPath)
    {
        _suppressHistoryEvent = true;
        try
        {
            _history.Replace(fullPath);
        }
        finally
        {
            _suppressHistoryEvent = false;
        }
    }

    void OnHistoryExternalLocationChanged(string location)
    {
        if (_suppressHistoryEvent || _disposed) return;
        void Run() => _ = NavigateCoreAsync(location, RouterNavigationKind.ExternalHistory, null, null, CancellationToken.None);
        if (_dispatcher is null || _dispatcher.CheckAccess()) Run();
        else _dispatcher.Post(Run);
    }

    // ------------------------------------------------------------ 供 RouterView / RouterOutlet 使用的内部视图辅助

    internal void AttachDispatcher(IDispatcher? dispatcher) => _dispatcher = dispatcher;

    internal Component GetOrCreateShellInstance(RouteNode shellNode, RouteContext context)
    {
        if (_shellInstances.TryGetValue(shellNode.Id, out var existing))
            return existing;

        Component created = shellNode switch
        {
            ShellRoute sr when sr.SyncFactory is not null => sr.SyncFactory(context),
            StatefulShellRoute ssr => ssr.Factory(context),
            _ => throw new RouterException($"Shell route '{shellNode.Id}' has no synchronous factory."),
        };
        created.Key = "shell:" + shellNode.Id;
        _shellInstances[shellNode.Id] = created;
        return created;
    }

    internal BranchState? TryGetBranchState(string shellId) =>
        _shellBranches.TryGetValue(shellId, out var s) ? s : null;

    internal Component? CreateLoadingFallback(RouteStackEntry entry)
    {
        var ctx = new RouteContext(this, entry.Match, entry.Extra);
        var builder = entry.Match.Compiled.LoadingBuilder ?? _defaultLoadingBuilder;
        return builder?.Invoke(ctx);
    }

    internal Component? CreateErrorFallback(RouteStackEntry entry)
    {
        if (entry.Error is null) return null;
        var ctx = new RouteErrorContext(this, entry.Match.Location, entry.Error, entry.Match);
        var builder = entry.Match.Compiled.ErrorBuilder ?? _defaultErrorBuilder;
        return builder?.Invoke(ctx);
    }

    void VerifyAccess() => _dispatcher?.VerifyAccess();

    static NavigationKind ToUiNavKind(RouterNavigationKind kind) => kind switch
    {
        RouterNavigationKind.Push => NavigationKind.Push,
        RouterNavigationKind.Pop => NavigationKind.Pop,
        RouterNavigationKind.Replace => NavigationKind.Replace,
        RouterNavigationKind.PopToRoot => NavigationKind.PopToRoot,
        RouterNavigationKind.Back => NavigationKind.Back,
        _ => NavigationKind.Replace,
    };

    static NavigationEventArgs MakeNavArgs(
        RouterNavigationKind kind,
        RouteStackEntry? source,
        RouteStackEntry? target,
        object? parameter,
        object? result = null) =>
        new(ToUiNavKind(kind), null, null, target?.FullPath, parameter, result);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _history.ExternalLocationChanged -= OnHistoryExternalLocationChanged;
        _activeNavCts?.Cancel();
        _activeNavCts?.Dispose();
        foreach (var shell in _shellInstances.Values)
            if (shell is IDisposable d) d.Dispose();
        _shellInstances.Clear();
    }
}
