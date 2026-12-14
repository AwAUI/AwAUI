using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Router;

/// <summary>
/// 声明式路由链接组件：点击触发 <see cref="Router"/> 导航，并根据当前路由自动切换激活类名与 <c>aria-current</c>。
/// </summary>
public sealed partial class RouterLink : Component
{
    /// <summary>目标路径（例如 <c>"/about"</c> 或 <c>"/users/42?tab=posts"</c>）。</summary>
    public string? To { get; set; }

    /// <summary>目标命名路由（若设置，优先于 <see cref="To"/>）。</summary>
    public string? RouteName { get; set; }

    /// <summary>命名路由路径参数。</summary>
    public IReadOnlyDictionary<string, object?>? Params { get; set; }

    /// <summary>命名路由查询参数。</summary>
    public IReadOnlyDictionary<string, object?>? Query { get; set; }

    /// <summary>导航附加内存扩展对象。</summary>
    public object? Extra { get; set; }

    /// <summary>是否使用 Replace 而非 Go（默认 false）。</summary>
    public bool Replace { get; set; }

    /// <summary>是否使用栈式 Push 而非 Go（默认 false）。</summary>
    public bool Push { get; set; }

    /// <summary>激活判定是否要求精确匹配（默认 false 表示前缀匹配）。</summary>
    public bool Exact { get; set; }

    /// <summary>路由激活时附加的 CSS 类名（默认 <c>"active"</c>）。</summary>
    public string ActiveClass { get; set; } = "active";

    /// <summary>元素 id。</summary>
    public string? Id { get; set; }

    /// <summary>附加样式类。</summary>
    public ClassValue Class { get; set; }

    /// <summary>内联样式。</summary>
    public StyleValue Style { get; set; }

    /// <summary>便捷文本标签（当未提供 <see cref="Children"/> 时渲染）。</summary>
    public string? Label { get; set; }

    /// <summary>子节点内容。</summary>
    public NodeList? Children { get; set; }

    /// <inheritdoc />
    protected override Node Build()
    {
        var router = this.UseRouter();
        string targetPath = ResolveTargetPath(router);
        bool isActive = !string.IsNullOrEmpty(RouteName)
            ? router.IsActiveName(RouteName!)
            : router.IsActive(targetPath, Exact);

        string baseCls = Class.IsEmpty ? "aw-router-link" : "aw-router-link " + Class.Text;
        var cls = isActive && !string.IsNullOrWhiteSpace(ActiveClass)
            ? new ClassValue(baseCls + " " + ActiveClass)
            : new ClassValue(baseCls);

        var children = new NodeList();
        if (Children is { Count: > 0 })
            children.AddRange(Children);
        else if (!string.IsNullOrEmpty(Label))
            children.Add(new AwAUI.UI.Text(Label));

        var el = new Div
        {
            Id = Id,
            Class = cls,
            Style = Style,
            Children = children,
            OnClick = _ => OnNavigate(router, targetPath),
        };
        el.Attributes["role"] = "link";
        el.Attributes["data-href"] = targetPath;
        if (isActive)
        {
            el.Attributes["data-active"] = "";
            el.Attributes["aria-current"] = "page";
        }
        return el;
    }

    string ResolveTargetPath(Router router)
    {
        if (!string.IsNullOrEmpty(RouteName))
            return router.ResolveNamedLocation(RouteName!, Params, Query);
        return string.IsNullOrWhiteSpace(To) ? "/" : To!;
    }

    void OnNavigate(Router router, string targetPath)
    {
        if (Push) _ = router.PushAsync(targetPath, Extra);
        else if (Replace) _ = router.ReplaceAsync(targetPath, Extra);
        else _ = router.GoAsync(targetPath, Extra);
    }
}
