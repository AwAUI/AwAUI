using System;

namespace AwAUI.Router;

/// <summary>
/// 显式声明页面路由路径（可用于纯 C# 页面组件或 <c>.awaui</c> 文件的 <c>@code</c> 块，覆盖文件式路由的默认路径推导）。
/// 同时支持 <c>:id</c> 与 <c>{id:int}</c> 两种参数语法；以 <c>/</c> 开头表示绝对路径，否则相对所在目录拼接。
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class RouteAttribute : Attribute
{
    public RouteAttribute(string template) => Template = template ?? throw new ArgumentNullException(nameof(template));

    /// <summary>路由路径模板。</summary>
    public string Template { get; }
}

/// <summary>为文件式路由页面声明唯一路由名称，以便使用 <c>GoNamedAsync</c> / <c>PushNamedAsync</c> 跳转。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RouteNameAttribute : Attribute
{
    public RouteNameAttribute(string name) => Name = name ?? throw new ArgumentNullException(nameof(name));

    /// <summary>路由名称。</summary>
    public string Name { get; }
}

/// <summary>为文件式路由页面声明常用元数据（标题、图标、登录鉴权）。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RouteMetaAttribute : Attribute
{
    /// <summary>页面标题。</summary>
    public string? Title { get; set; }

    /// <summary>页面图标。</summary>
    public string? Icon { get; set; }

    /// <summary>是否需要登录鉴权。</summary>
    public bool RequiresAuth { get; set; }
}

/// <summary>为文件式路由页面追加任意自定义键值元数据（可重复标注）。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
public sealed class RouteMetaEntryAttribute : Attribute
{
    public RouteMetaEntryAttribute(string key, object? value)
    {
        Key = key ?? throw new ArgumentNullException(nameof(key));
        Value = value;
    }

    public string Key { get; }

    public object? Value { get; }
}

/// <summary>声明进入该路由时的静态重定向规则。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RouteRedirectAttribute : Attribute
{
    public RouteRedirectAttribute(string targetLocation) => TargetLocation = targetLocation ?? throw new ArgumentNullException(nameof(targetLocation));

    /// <summary>重定向目标路径。</summary>
    public string TargetLocation { get; }

    /// <summary>是否为永久重定向（默认 false 表示临时重定向）。</summary>
    public bool Permanent { get; set; }
}

/// <summary>调整文件式路由在同一目录下的注册顺序（越小越靠前）。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RouteOrderAttribute : Attribute
{
    public RouteOrderAttribute(int order) => Order = order;

    public int Order { get; }
}

/// <summary>标记位于路由目录中的辅助组件，文件式路由生成器将跳过该类型而不为其生成路由。</summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class RouteIgnoreAttribute : Attribute
{
}
