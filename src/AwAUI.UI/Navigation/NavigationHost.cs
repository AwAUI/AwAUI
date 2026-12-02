using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.UI;

/// <summary>
/// 导航宿主：一个普通组件 / 元素，把 <see cref="NavigationStack"/> 的页面栈接入现有协调、布局与渲染管线。
/// 后台页面继续以 <c>display:none</c> 挂载（并带 <c>inert</c> 与 <c>aria-hidden</c>），因此组件状态、
/// 输入内容与滚动控制器在前进后保留；返回时按 <see cref="NavigationEntry.Key"/> 复用同一页面实例。
/// </summary>
/// <example>
/// <code>
/// var routes = new RouteTable()
///     .Map&lt;HomePage&gt;("home")
///     .Map&lt;DetailPage, DetailArgs&gt;("detail", args => new DetailPage { ItemId = args.Id });
/// var host = new NavigationHost { Routes = routes, InitialRoute = "home" };
/// </code>
/// </example>
public sealed class NavigationHost : Component
{
    readonly NavigationStack _navigator;
    readonly Action _invalidateNavigation;
    readonly Action _platformBackRequested;
    IBackButtonService? _backButtonService;

    /// <summary>创建一个拥有独立导航作用域的宿主。</summary>
    public NavigationHost()
    {
        _navigator = new NavigationStack();
        _invalidateNavigation = Invalidate;
        _platformBackRequested = OnPlatformBackRequested;
        _navigator.Navigated += _ => Invalidate();
    }

    /// <summary>本宿主的导航服务。页面内也可通过上下文用 <c>UseNavigator()</c> 取得同一个实例。</summary>
    public Navigator Navigator => _navigator;

    /// <summary>路由表。可以在挂载前声明式赋值；替换它只影响之后的导航。</summary>
    public RouteTable Routes
    {
        get => _navigator.Routes;
        set => _navigator.Routes = value;
    }

    /// <summary>首次挂载时自动压入的路由；null 或空表示初始为空栈。</summary>
    public string? InitialRoute { get; set; }

    /// <summary>
    /// 可选的平台返回键来源（<see cref="IBackButtonService"/>）。平台接线未完成前，应用或测试也可以提供自己的实现；
    /// 桌面快捷键与 Android / Browser 的系统事件应桥接到这个接口（TODO，见平台包）。
    /// </summary>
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

    /// <summary>宿主根元素的 id。</summary>
    public string? Id { get; set; }

    /// <summary>追加到宿主根元素上的 class；框架始终保留 <c>aw-navigation-host</c>。</summary>
    public ClassValue Class { get; set; }

    /// <summary>宿主根元素的内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        var current = _navigator.CurrentEntry;
        var stack = _navigator.Stack;
        var children = new NodeList(stack.Count);
        for (int i = 0; i < stack.Count; i++)
        {
            var entry = stack[i];
            children.Add(new NavigationPageHost
            {
                Key = entry.Key,
                Entry = entry,
                IsCurrent = ReferenceEquals(entry, current),
            });
        }

        var host = new Div
        {
            Id = Id,
            Class = HostClass(Class),
            Style = Style,
            Children = children,
        };
        host.Attributes["part"] = "host";
        return stack.Count == 0 ? host : Context.Provide<Navigator>(_navigator, host);
    }

    /// <inheritdoc />
    protected override void OnMount()
    {
        _navigator.Attach(_root?.Dispatcher, _invalidateNavigation);
        if (_backButtonService is not null) _backButtonService.BackRequested += _platformBackRequested;
        if (_navigator.Stack.Count == 0 && !string.IsNullOrEmpty(InitialRoute))
        {
            _extraBuildAllowed = true;
            _ = _navigator.Push(InitialRoute!);
        }
    }

    /// <inheritdoc />
    protected override void OnUnmount()
    {
        if (_backButtonService is not null) _backButtonService.BackRequested -= _platformBackRequested;
        _navigator.Detach(_invalidateNavigation);
    }

    /// <inheritdoc />
    protected override bool PropsEqual(Component other)
    {
        var o = (NavigationHost)other;
        return ReferenceEquals(Routes, o.Routes)
            && string.Equals(InitialRoute, o.InitialRoute, StringComparison.Ordinal)
            && ReferenceEquals(BackButtonService, o.BackButtonService)
            && string.Equals(Id, o.Id, StringComparison.Ordinal)
            && Class == o.Class
            && Style == o.Style;
    }

    /// <inheritdoc />
    protected override void AdoptProps(Component other)
    {
        var o = (NavigationHost)other;
        Routes = o.Routes;
        InitialRoute = o.InitialRoute;
        BackButtonService = o.BackButtonService;
        Id = o.Id;
        Class = o.Class;
        Style = o.Style;
    }

    static ClassValue HostClass(ClassValue extra) =>
        extra.IsEmpty ? new ClassValue("aw-navigation-host") : new ClassValue("aw-navigation-host " + extra.Text);

    void OnPlatformBackRequested()
    {
        var task = _navigator.OnBackRequested();
        task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>单个页面的挂载包装：条目被移出树时，在页面组件卸载完成之后释放 IDisposable。</summary>
    sealed class NavigationPageHost : Component
    {
        public NavigationEntry Entry { get; set; } = null!;

        public bool IsCurrent { get; set; }

        protected override Node Build()
        {
            var page = Entry.Page;
            var wrapper = new Div { Children = { page } };
            wrapper.Attributes["part"] = "page";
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
            if (Entry.LifecycleState == NavigationLifecycleState.Destroyed && Entry.Page is IDisposable disposable)
                disposable.Dispose();
        }

        protected override bool PropsEqual(Component other)
        {
            var o = (NavigationPageHost)other;
            return ReferenceEquals(Entry, o.Entry) && IsCurrent == o.IsCurrent;
        }

        protected override void AdoptProps(Component other)
        {
            var o = (NavigationPageHost)other;
            Entry = o.Entry;
            IsCurrent = o.IsCurrent;
        }
    }
}
