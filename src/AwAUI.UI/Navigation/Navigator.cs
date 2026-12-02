using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AwAUI.UI;

/// <summary>
/// 应用面对的导航服务（design/29）。每个 <see cref="NavigationHost"/> 提供一个独立作用域；
/// 页面在 <c>Build()</c> 或事件处理器中通过 <c>Use&lt;Navigator&gt;()</c>（或 <c>UseNavigator()</c>）取得。
/// 按 design/01 的程序集约束，AwAUI.UI 不导出接口，因此这是抽象类而不是接口。
/// </summary>
public abstract class Navigator
{
    /// <summary>当前栈的不可变快照，栈底在前、栈顶在后。每次导航都会产生新快照。</summary>
    public abstract IReadOnlyList<NavigationEntry> Stack { get; }

    /// <summary>栈顶条目；空栈时为 null。</summary>
    public abstract NavigationEntry? CurrentEntry { get; }

    /// <summary>是否可以返回上一页。</summary>
    public abstract bool CanGoBack { get; }

    /// <summary>压入页面并返回其结果 Task；页面之后调用 <see cref="Pop"/> 时 Task 完成。</summary>
    /// <exception cref="NavigationException">路由未注册或页面无法创建。</exception>
    /// <exception cref="ArgumentException">参数类型与注册类型不符。</exception>
    public abstract Task<object?> Push(string route, object? args = null);

    /// <summary>压入页面并返回其结果 Task；泛型形式用于表达调用点的参数类型。</summary>
    public virtual Task<object?> Push<TArgs>(string route, TArgs args) => Push(route, (object?)args);

    /// <summary>
    /// 显式弹出栈顶页面并携带结果。该方法是页面完成自身时的提交动作，不询问 <see cref="Component.CanNavigateAway(NavigatingEventArgs)"/>；
    /// 用户返回请使用 <see cref="GoBack"/>。
    /// </summary>
    public abstract void Pop(object? result = null);

    /// <summary>请求返回上一页；会询问栈顶页面的守卫。返回 false 表示没有上一页或被拦截 / 取消。</summary>
    public abstract Task<bool> GoBack();

    /// <summary>用新页面替换栈顶页面。被替换页面的结果 Task 被取消。</summary>
    public abstract Task Replace(string route, object? args = null);

    /// <summary>弹出到根页面。被移除页面的结果 Task 被取消。</summary>
    public abstract Task PopToRoot();

    /// <summary>
    /// 处理一次平台返回请求：先触发 <see cref="BackRequested"/> 让应用拦截；未处理时执行 <see cref="GoBack"/>。
    /// 返回值表示导航层是否已处理（平台据此决定是否执行退出等默认行为）。
    /// </summary>
    public abstract Task<bool> OnBackRequested();

    /// <summary>导航即将发生；设置 <see cref="NavigatingEventArgs.Cancel"/> 取消。适合应用级拦截与埋点。</summary>
    public abstract event Action<NavigatingEventArgs>? Navigating;

    /// <summary>页面已经离开前景。</summary>
    public abstract event Action<NavigationEventArgs>? NavigatedFrom;

    /// <summary>导航完成、目标页面进入前景（或栈为空）之后触发。</summary>
    public abstract event Action<NavigationEventArgs>? Navigated;

    /// <summary>平台返回请求首先送达这里；设置 <see cref="BackRequestedEventArgs.Handled"/> 可阻止默认的返回上一页。</summary>
    public abstract event Action<BackRequestedEventArgs>? BackRequested;
}
