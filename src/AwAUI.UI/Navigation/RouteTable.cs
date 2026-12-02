using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace AwAUI.UI;

/// <summary>
/// 声明式路由表（design/29 D3）：把短字符串路由名映射到页面工厂。
/// 路由不是 URL；深链与地址栏同步由应用激活层在入口调用 <see cref="Navigator.Push(string, object?)"/>。
/// </summary>
public sealed class RouteTable
{
    readonly Dictionary<string, RouteDefinition> _routes = new(StringComparer.Ordinal);

    /// <summary>已注册的路由名。</summary>
    public IEnumerable<string> RouteNames => _routes.Keys;

    /// <summary>注册无参数页面。页面由公共无参构造函数创建。</summary>
    public RouteTable Map<TPage>(string name) where TPage : Component, new()
    {
        ValidateName(name);
        Add(name, new RouteDefinition(name, null, _ => new TPage()));
        return this;
    }

    /// <summary>
    /// 注册带参数页面。优先调用公共构造函数 <c>TPage(TArgs)</c>；没有该构造函数时调用公共无参构造函数，
    /// 页面仍可从 <see cref="NavigationEventArgs.Parameter"/> 或 <see cref="NavigationEntry.Parameter"/> 读取参数。
    /// 需要对象初始化器或服务注入时请使用带工厂的重载。
    /// </summary>
    public RouteTable Map<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TPage, TArgs>(string name)
        where TPage : Component
    {
        ValidateName(name);
        Add(name, new RouteDefinition(name, typeof(TArgs), static args => CreatePage<TPage, TArgs>(args)));
        return this;
    }

    /// <summary>注册带参数页面，并使用类型安全工厂创建页面（AOT / 剪裁友好的首选形式）。</summary>
    public RouteTable Map<TPage, TArgs>(string name, Func<TArgs, TPage> factory) where TPage : Component
    {
        ValidateName(name);
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        Add(name, new RouteDefinition(name, typeof(TArgs), args => factory((TArgs)args!)));
        return this;
    }

    /// <summary>注册自定义工厂。参数类型为 null 表示该路由不接受参数；否则用于导航时的类型检查。</summary>
    public RouteTable Map(string name, Func<object?, Component> factory, Type? parameterType = null)
    {
        ValidateName(name);
        if (factory is null) throw new ArgumentNullException(nameof(factory));
        ValidateParameterType(parameterType);
        Add(name, new RouteDefinition(name, parameterType, factory));
        return this;
    }

    /// <summary>路由是否已注册。</summary>
    public bool Contains(string name) => name is not null && _routes.ContainsKey(name);

    internal RouteDefinition Resolve(string route)
    {
        if (string.IsNullOrEmpty(route)) throw new ArgumentException("Route name cannot be null or empty.", nameof(route));
        return _routes.TryGetValue(route, out var definition)
            ? definition
            : throw new NavigationException("Route '" + route + "' is not registered.");
    }

    void Add(string name, RouteDefinition definition)
    {
        if (_routes.ContainsKey(name))
            throw new ArgumentException("Route '" + name + "' is already registered.", nameof(name));
        _routes.Add(name, definition);
    }

    static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Route name cannot be null, empty or whitespace.", nameof(name));
    }

    static void ValidateParameterType(Type? parameterType)
    {
        if (parameterType is not null && parameterType.ContainsGenericParameters)
            throw new ArgumentException("Route parameter type cannot be an open generic type.", nameof(parameterType));
    }

    static TPage CreatePage<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TPage, TArgs>(object? args)
        where TPage : Component
    {
        var pageType = typeof(TPage);
        var typedConstructor = pageType.GetConstructor(new[] { typeof(TArgs) });
        try
        {
            if (typedConstructor is not null) return (TPage)typedConstructor.Invoke(new[] { args });
            var defaultConstructor = pageType.GetConstructor(Type.EmptyTypes);
            if (defaultConstructor is not null) return (TPage)defaultConstructor.Invoke(null);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw new NavigationException("The constructor of page '" + pageType.FullName + "' threw an exception.", ex.InnerException);
        }
        throw new NavigationException(
            "Page '" + pageType.FullName + "' needs a public constructor, or the route must be registered with a factory.");
    }

    internal sealed class RouteDefinition
    {
        public RouteDefinition(string name, Type? parameterType, Func<object?, Component> factory)
        {
            Name = name;
            ParameterType = parameterType;
            Factory = factory;
        }

        public string Name { get; }

        public Type? ParameterType { get; }

        public Func<object?, Component> Factory { get; }

        public void ValidateParameter(object? parameter)
        {
            if (ParameterType is null)
            {
                if (parameter is not null)
                    throw new ArgumentException("Route '" + Name + "' does not accept a navigation parameter.", nameof(parameter));
                return;
            }
            if (parameter is null)
            {
                if (ParameterType.IsValueType && Nullable.GetUnderlyingType(ParameterType) is null)
                    throw new ArgumentException("Route '" + Name + "' requires a non-null " + ParameterType.Name + " parameter.", nameof(parameter));
                return;
            }
            if (!ParameterType.IsInstanceOfType(parameter))
                throw new ArgumentException(
                    "Route '" + Name + "' requires parameter type '" + ParameterType.FullName + "', got '" + parameter.GetType().FullName + "'.",
                    nameof(parameter));
        }
    }
}
