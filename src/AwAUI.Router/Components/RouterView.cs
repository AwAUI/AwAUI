using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>传递给嵌套 <see cref="RouterOutlet"/> 的统一层级上下文（同时支持普通 ShellRoute 与多分支 StatefulShellRoute）。</summary>
internal sealed class RouterOutletScope
{
    public RouterOutletScope(
        Router router,
        IReadOnlyList<RouteStackEntry> entries,
        int depth,
        RouteStackEntry? activeEntry,
        StatefulShellRoute? statefulShell = null,
        Router.BranchState? branchState = null)
    {
        Router = router;
        Entries = entries;
        Depth = depth;
        ActiveEntry = activeEntry;
        StatefulShell = statefulShell;
        BranchState = branchState;
    }

    public Router Router { get; }

    public IReadOnlyList<RouteStackEntry> Entries { get; }

    public int Depth { get; }

    public RouteStackEntry? ActiveEntry { get; }

    public StatefulShellRoute? StatefulShell { get; }

    public Router.BranchState? BranchState { get; }
}

/// <summary>
/// 路由根视图宿主：把 <see cref="Router"/> 接入 AwAUI 组件树，自动订阅路由状态、注入上下文，
/// 并桥接平台返回键（<see cref="IBackButtonService"/>）。
/// </summary>
public sealed partial class RouterView : Component
{
    readonly Action _platformBackRequested;
    readonly Action<AppActivationArgs> _platformActivated;
    IBackButtonService? _backButtonService;
    IAppActivationService? _activationService;

    public RouterView()
    {
        _platformBackRequested = OnPlatformBackRequested;
        _platformActivated = OnPlatformActivated;
    }

    /// <summary>绑定的路由器实例。</summary>
    public Router? Router { get; set; }

    /// <summary>可选的平台返回键来源。</summary>
    public IBackButtonService? BackButtonService
    {
        get => _backButtonService;
        set
        {
            if (ReferenceEquals(_backButtonService, value)) return;
            if (_mounted && _backButtonService is not null) _backButtonService.BackRequested -= _platformBackRequested;
            _backButtonService = value;
            if (_mounted && _backButtonService is not null) _backButtonService.BackRequested += _platformBackRequested;
        }
    }

    /// <summary>
    /// 可选的平台外部唤起 / DeepLink 服务（<see cref="IAppActivationService"/>）：
    /// 挂载时若存在冷启动 URI 则自动跳转，运行期收到新的 URI 唤起时自动调用 <see cref="Router.HandleDeepLinkAsync"/>。
    /// </summary>
    public IAppActivationService? ActivationService
    {
        get => _activationService;
        set
        {
            if (ReferenceEquals(_activationService, value)) return;
            if (_mounted && _activationService is not null) _activationService.Activated -= _platformActivated;
            _activationService = value;
            if (_mounted && _activationService is not null) _activationService.Activated += _platformActivated;
        }
    }

    /// <summary>是否在挂载时自动初始化路由（默认 true）。</summary>
    public bool AutoInitialize { get; set; } = true;

    /// <summary>宿主根元素的 id。</summary>
    public string? Id { get; set; }

    /// <summary>追加到根元素的 class；框架始终保留 <c>aw-router-view</c>。</summary>
    public ClassValue Class { get; set; }

    /// <summary>宿主根元素的内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        var router = Router;
        if (router is null)
            return new Div { Id = Id, Class = HostClass(Class), Style = Style };

        // 在 Build 中读取 State<RouteSnapshot>，建立响应式订阅
        var snapshot = router.Current;
        Node content = RouterRendering.RenderAtDepth(router, snapshot.Stack, depth: 0, snapshot.CurrentEntry);

        var host = new Div
        {
            Id = Id,
            Class = HostClass(Class),
            Style = Style,
            Children = { content },
        };
        host.Attributes["part"] = "router-view";
        return Context.Provide(router, host);
    }

    /// <inheritdoc />
    protected override void OnMount()
    {
        Router?.AttachDispatcher(_root?.Dispatcher);
        if (_backButtonService is not null) _backButtonService.BackRequested += _platformBackRequested;
        if (_activationService is not null) _activationService.Activated += _platformActivated;

        if (Router is not null)
        {
            var initialUri = _activationService?.InitialActivation is { Kind: AppActivationKind.Uri, Uri: { } u } ? u : null;
            if (initialUri is not null)
            {
                _extraBuildAllowed = true;
                _ = Router.HandleDeepLinkAsync(initialUri);
            }
            else if (AutoInitialize)
            {
                _extraBuildAllowed = true;
                _ = Router.EnsureInitializedAsync();
            }
        }
    }

    /// <inheritdoc />
    protected override void OnUnmount()
    {
        if (_backButtonService is not null) _backButtonService.BackRequested -= _platformBackRequested;
        if (_activationService is not null) _activationService.Activated -= _platformActivated;
        Router?.AttachDispatcher(null);
    }

    void OnPlatformBackRequested()
    {
        if (Router is null) return;
        var task = Router.OnBackRequestedAsync();
        task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    void OnPlatformActivated(AppActivationArgs args)
    {
        if (Router is null || args.Kind != AppActivationKind.Uri || args.Uri is null) return;
        var task = Router.HandleDeepLinkAsync(args.Uri);
        task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    static ClassValue HostClass(ClassValue extra) =>
        extra.IsEmpty ? new ClassValue("aw-router-view") : new ClassValue("aw-router-view " + extra.Text);
}

/// <summary>
/// 嵌套布局出口占位组件：放在 <see cref="ShellRoute"/>、<see cref="StatefulShellRoute"/> 或父级 <c>_Layout.awaui</c> 中，
/// 自动渲染下一层级匹配的布局壳、多分支状态保持容器或目标页面组件。
/// </summary>
public sealed partial class RouterOutlet : Component
{
    /// <summary>可选容器 id。</summary>
    public string? Id { get; set; }

    /// <summary>可选附加 class。</summary>
    public ClassValue Class { get; set; }

    /// <summary>可选内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        if (!TryUse<RouterOutletScope>(out var scope))
            return new Div { Id = Id, Class = OutletClass(Class), Style = Style };

        // 订阅路由器响应式状态，确保布局壳不重建时内部 Outlet 也能精准刷新
        var snapshot = scope.Router.Current;
        Node rendered;
        if (scope.StatefulShell is not null && scope.BranchState is not null)
        {
            rendered = RouterRendering.RenderStatefulBranches(
                scope.Router,
                scope.StatefulShell,
                scope.BranchState,
                scope.Depth);
        }
        else
        {
            rendered = RouterRendering.RenderAtDepth(
                scope.Router,
                scope.Entries,
                scope.Depth,
                scope.ActiveEntry ?? snapshot.CurrentEntry);
        }

        if (Id is null && Class.IsEmpty && Style.IsEmpty)
            return rendered;

        var box = new Div
        {
            Id = Id,
            Class = OutletClass(Class),
            Style = Style,
            Children = { rendered },
        };
        box.Attributes["part"] = "router-outlet";
        return box;
    }

    static ClassValue OutletClass(ClassValue extra) =>
        extra.IsEmpty ? new ClassValue("aw-router-outlet") : new ClassValue("aw-router-outlet " + extra.Text);
}

/// <summary>路由树递归渲染核心：统一处理 Shell 复用、StatefulShell 多分支状态保留、栈式后台页保留及销毁释放。</summary>
internal static class RouterRendering
{
    public static Node RenderAtDepth(Router router, IReadOnlyList<RouteStackEntry> entries, int depth, RouteStackEntry? activeEntry)
    {
        if (entries.Count == 0) return new Fragment();

        // 若当前层所有栈条目共享同一个布局壳节点，则提升该布局壳为单一复用实例，由其内部 RouterOutlet 渲染下层条目栈
        var firstChain = entries[0].Match.MatchedChain;
        if (depth < firstChain.Count && firstChain[depth] is ShellRoute or StatefulShellRoute)
        {
            var candidateShell = firstChain[depth];
            bool allShareShell = true;
            for (int i = 1; i < entries.Count; i++)
            {
                var c = entries[i].Match.MatchedChain;
                if (depth >= c.Count || !ReferenceEquals(c[depth], candidateShell))
                {
                    allShareShell = false;
                    break;
                }
            }

            if (allShareShell)
                return RenderShell(router, candidateShell, entries, depth, activeEntry);
        }

        // 否则按栈序渲染每个条目：后台条目以 display:none + inert + aria-hidden 保留组件实例与滚动状态
        var children = new NodeList(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            bool isCurrent = ReferenceEquals(entry, activeEntry) || (activeEntry is null && i == entries.Count - 1);
            children.Add(new RouteEntryHost
            {
                Key = entry.Key,
                Router = router,
                Entry = entry,
                Depth = depth,
                IsCurrent = isCurrent,
                IsLoading = entry.IsLoading,
                LeafInstance = entry.LeafInstance,
                Error = entry.Error,
            });
        }
        return new Fragment(children);
    }

    public static Node RenderStatefulBranches(
        Router router,
        StatefulShellRoute shell,
        Router.BranchState branchState,
        int depth)
    {
        var nodes = new NodeList(shell.Branches.Count);
        for (int i = 0; i < shell.Branches.Count; i++)
        {
            var branchStack = branchState.Stacks[i];
            if (branchStack.Count == 0) continue;

            bool isActive = i == branchState.ActiveIndex;
            var branchTop = branchStack[branchStack.Count - 1];
            Node branchContent = RenderAtDepth(router, branchStack, depth, branchTop);

            var branchContainer = new Div
            {
                Key = "branch:" + shell.Branches[i].Id,
                Children = { branchContent },
            };
            branchContainer.Attributes["part"] = "router-branch";
            branchContainer.Attributes["data-branch"] = shell.Branches[i].Id;
            if (isActive)
            {
                branchContainer.Attributes["data-active"] = "";
            }
            else
            {
                branchContainer.Style = "display:none";
                branchContainer.Attributes["aria-hidden"] = "true";
                branchContainer.Attributes["inert"] = "";
            }
            nodes.Add(branchContainer);
        }
        return new Fragment(nodes);
    }

    static Node RenderShell(Router router, RouteNode shellNode, IReadOnlyList<RouteStackEntry> entries, int depth, RouteStackEntry? activeEntry)
    {
        var top = activeEntry ?? entries[entries.Count - 1];
        var shellCtx = new RouteContext(router, top.Match, top.Extra);
        var shellComponent = router.GetOrCreateShellInstance(shellNode, shellCtx);

        RouterOutletScope nextScope = shellNode is StatefulShellRoute statefulShell
            ? new RouterOutletScope(router, entries, depth + 1, top, statefulShell, router.TryGetBranchState(statefulShell.Id))
            : new RouterOutletScope(router, entries, depth + 1, top);

        return Context.Provide(nextScope, shellComponent);
    }

    internal static Node RenderSingleEntryAtDepth(Router router, RouteStackEntry entry, int depth)
    {
        var chain = entry.Match.MatchedChain;
        if (depth < chain.Count - 1 && chain[depth] is ShellRoute or StatefulShellRoute)
            return RenderShell(router, chain[depth], new[] { entry }, depth, entry);

        if (entry.Error is not null)
        {
            var errorView = router.CreateErrorFallback(entry);
            if (errorView is not null) return errorView;
            return new Div
            {
                Class = "aw-router-error",
                Children = { new AwAUI.UI.Text(entry.Error.Message) },
            };
        }

        if (entry.IsLoading)
        {
            var loadingView = router.CreateLoadingFallback(entry);
            if (loadingView is not null) return loadingView;
            return new Div { Class = "aw-router-loading" };
        }

        return entry.LeafInstance ?? (Node)new Fragment();
    }

    /// <summary>单个路由栈条目宿主：后台页隐藏保留状态；销毁卸载时自动释放 <see cref="IDisposable"/> 页面实例。</summary>
    sealed class RouteEntryHost : Component
    {
        public Router Router { get; set; } = null!;
        public RouteStackEntry Entry { get; set; } = null!;
        public int Depth { get; set; }
        public bool IsCurrent { get; set; }
        public bool IsLoading { get; set; }
        public Component? LeafInstance { get; set; }
        public Exception? Error { get; set; }

        protected override Node Build()
        {
            Node content = RenderSingleEntryAtDepth(Router, Entry, Depth);
            var wrapper = new Div { Children = { content } };
            wrapper.Attributes["part"] = "route-entry";
            if (IsCurrent)
            {
                wrapper.Attributes["data-current"] = "";
            }
            else
            {
                wrapper.Style = "display:none";
                wrapper.Attributes["aria-hidden"] = "true";
                wrapper.Attributes["inert"] = "";
            }
            return wrapper;
        }

        protected override void OnUnmount()
        {
            if (Entry.LifecycleState == NavigationLifecycleState.Destroyed && Entry.LeafInstance is IDisposable disposable)
                disposable.Dispose();
        }

        protected override bool PropsEqual(Component other)
        {
            var o = (RouteEntryHost)other;
            return ReferenceEquals(Router, o.Router)
                && ReferenceEquals(Entry, o.Entry)
                && Depth == o.Depth
                && IsCurrent == o.IsCurrent
                && IsLoading == o.IsLoading
                && ReferenceEquals(LeafInstance, o.LeafInstance)
                && ReferenceEquals(Error, o.Error);
        }

        protected override void AdoptProps(Component other)
        {
            var o = (RouteEntryHost)other;
            Router = o.Router;
            Entry = o.Entry;
            Depth = o.Depth;
            IsCurrent = o.IsCurrent;
            IsLoading = o.IsLoading;
            LeafInstance = o.LeafInstance;
            Error = o.Error;
        }
    }
}
