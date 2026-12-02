using System;
using System.Collections.Generic;

namespace AwAUI.UI;

/// <summary>导航条目在页面栈中的生命周期状态（design/29 D7）。</summary>
public enum NavigationLifecycleState : byte
{
    /// <summary>条目与页面实例已经创建，还没有进入前景。</summary>
    Created,

    /// <summary>条目位于栈顶，页面在前景显示。</summary>
    Active,

    /// <summary>条目仍保留在栈中，但上方已有其他页面；页面实例与状态保留。</summary>
    Backgrounded,

    /// <summary>条目已从栈中移除；页面从界面树上卸载后由导航宿主释放。</summary>
    Destroyed,
}

/// <summary>导致栈变化的操作种类。</summary>
public enum NavigationKind : byte
{
    /// <summary>压入新页面。</summary>
    Push,

    /// <summary>页面显式弹出自身（可携带结果）。</summary>
    Pop,

    /// <summary>用新页面替换栈顶页面。</summary>
    Replace,

    /// <summary>弹出到根页面。</summary>
    PopToRoot,

    /// <summary>系统 / 应用请求的返回导航。</summary>
    Back,
}

/// <summary>导航操作使用的公共上下文。</summary>
public class NavigationEventArgs
{
    internal NavigationEventArgs(NavigationKind kind, NavigationEntry? sourceEntry, NavigationEntry? targetEntry,
        string? targetRoute, object? parameter, object? result = null)
    {
        Kind = kind;
        SourceEntry = sourceEntry;
        TargetEntry = targetEntry;
        SourceRoute = sourceEntry?.Route;
        TargetRoute = targetRoute;
        Parameter = parameter;
        Result = result;
    }

    /// <summary>操作种类。</summary>
    public NavigationKind Kind { get; }

    /// <summary>离开前景的条目；初始导航时为 null。</summary>
    public NavigationEntry? SourceEntry { get; }

    /// <summary>进入前景的条目；最后一页被显式弹出时可以为 null。</summary>
    public NavigationEntry? TargetEntry { get; }

    /// <summary>离开前景的路由名；初始导航时为 null。</summary>
    public string? SourceRoute { get; }

    /// <summary>目标路由名；弹出最后一页时为 null。</summary>
    public string? TargetRoute { get; }

    /// <summary>传给目标页面的参数；返回导航时通常为 null。</summary>
    public object? Parameter { get; }

    /// <summary>弹出页面携带的结果；没有结果或非弹出操作时为 null。</summary>
    public object? Result { get; }
}

/// <summary>导航即将发生；把 <see cref="Cancel"/> 设为 true 可取消整个操作。</summary>
public sealed class NavigatingEventArgs : NavigationEventArgs
{
    internal NavigatingEventArgs(NavigationKind kind, NavigationEntry? sourceEntry, NavigationEntry? targetEntry,
        string? targetRoute, object? parameter)
        : base(kind, sourceEntry, targetEntry, targetRoute, parameter)
    {
    }

    /// <summary>是否取消本次导航。</summary>
    public bool Cancel { get; set; }
}

/// <summary>系统返回键 / 返回手势的导航处理参数。</summary>
public sealed class BackRequestedEventArgs
{
    /// <summary>应用已经自行处理本次返回请求；为 false 时导航栈执行默认的 <see cref="Navigator.GoBack"/>。</summary>
    public bool Handled { get; set; }
}

/// <summary>导航失败的异常（未注册路由、参数类型不符、页面工厂无法创建实例等）。</summary>
public class NavigationException : InvalidOperationException
{
    /// <summary>创建异常。</summary>
    public NavigationException(string message) : base(message) { }

    /// <summary>创建带内部异常的异常。</summary>
    public NavigationException(string message, Exception innerException) : base(message, innerException) { }
}

/// <summary>
/// 页面栈中的一个条目。条目是不可变的导航记录；<see cref="State"/> 是留给页面与导航层保存瞬态状态的内存状态袋。
/// </summary>
public sealed class NavigationEntry
{
    internal NavigationEntry(object key, string route, object? parameter, Component page)
    {
        Key = key;
        Route = route;
        Parameter = parameter;
        Page = page;
        LifecycleState = NavigationLifecycleState.Created;
    }

    /// <summary>条目身份；同时作为页面组件在协调器中的 <see cref="Node.Key"/>，返回时保留组件与元素状态。</summary>
    public object Key { get; }

    /// <summary>注册路由名。</summary>
    public string Route { get; }

    /// <summary>创建页面时传入的参数对象。</summary>
    public object? Parameter { get; }

    /// <summary>本条目的页面组件实例。每个条目只有一个实例；前进覆盖时保留，返回时复用。</summary>
    public Component Page { get; }

    /// <summary>内存状态袋（design/29：不定义磁盘持久化）。键由应用或页面约定。</summary>
    public IDictionary<string, object?> State { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);

    /// <summary>当前生命周期状态。</summary>
    public NavigationLifecycleState LifecycleState { get; internal set; }

    internal System.Threading.Tasks.TaskCompletionSource<object?> Completion { get; } =
        new(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc />
    public override string ToString() => Route + " (" + LifecycleState + ")";
}
