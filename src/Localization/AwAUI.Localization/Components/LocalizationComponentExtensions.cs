using System;
using System.Collections.Generic;
using AwAUI.UI;

namespace AwAUI.Localization;

/// <summary>
/// 组件上的本地化扩展：在 <c>Build()</c> 中调用会同时订阅「最近的 <see cref="LocalizationProvider"/>」与
/// 「管理器的当前文化 / 数据版本」，任一变化时本组件重建。
/// <para>C# 扩展方法需要显式接收者：在组件内写 <c>this.T("key")</c>；想直接写 <c>T("key")</c> 请派生 <see cref="LocalizedComponent"/>。</para>
/// </summary>
public static class LocalizationComponentExtensions
{
    /// <summary>取得最近祖先 <see cref="LocalizationProvider"/> 提供的管理器；没有时返回 <see cref="LocalizationManager.Default"/>。</summary>
    public static LocalizationManager UseLocalization(this Component component)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        return Resolve(component);
    }

    internal static LocalizationManager Resolve(Component component)
    {
        // 包含自身：提供者自己的 Build 也按同一规则解析（Manager 为 null 时继承上层）
        for (Component? c = component; c is not null; c = c.ParentComponent)
        {
            if (c is LocalizationProvider p && p.TryRead(out var manager)) return manager;
        }
        return LocalizationManager.Default;
    }

    /// <summary>翻译 <paramref name="key"/>。</summary>
    public static string T(this Component component, string key) => component.UseLocalization().T(key);

    /// <summary>翻译并以位置参数插值。</summary>
    public static string T(this Component component, string key, params object?[] args) => component.UseLocalization().T(key, args);

    /// <summary>翻译并以命名参数插值：<c>this.T("hello", ("name", user))</c>。</summary>
    public static string T(this Component component, string key, params (string Name, object? Value)[] args) => component.UseLocalization().T(key, args);

    /// <summary>翻译并以命名参数插值。</summary>
    public static string T(this Component component, string key, IReadOnlyDictionary<string, object?> args) => component.UseLocalization().T(key, args);

    /// <summary>复数翻译（见 <see cref="LocalizationManager.Plural(string, long, object?[])"/>）。</summary>
    public static string Plural(this Component component, string key, long count, params object?[] args) => component.UseLocalization().Plural(key, count, args);

    /// <summary>复数翻译（小数数量）。</summary>
    public static string Plural(this Component component, string key, double count, params object?[] args) => component.UseLocalization().Plural(key, count, args);

    /// <summary>复数翻译（decimal 数量，保留可见小数位）。</summary>
    public static string Plural(this Component component, string key, decimal count, params object?[] args) => component.UseLocalization().Plural(key, count, args);
}

/// <summary>
/// 可选的组件基类：提供不带 <c>this.</c> 前缀的 <see cref="T(string)"/> / <see cref="Plural(string, long, object?[])"/> 与 <see cref="Localization"/>。
/// 语义与 <see cref="LocalizationComponentExtensions"/> 相同。
/// </summary>
public abstract partial class LocalizedComponent : Component
{
    /// <summary>当前子树的本地化管理器（登记响应式依赖）。</summary>
    protected LocalizationManager Localization => LocalizationComponentExtensions.Resolve(this);

    /// <summary>当前文化是否从右向左书写（登记响应式依赖）。</summary>
    protected bool IsRightToLeft => Localization.IsRightToLeft.Value;

    /// <summary>翻译 <paramref name="key"/>。</summary>
    protected string T(string key) => Localization.T(key);

    /// <summary>翻译并以位置参数插值。</summary>
    protected string T(string key, params object?[] args) => Localization.T(key, args);

    /// <summary>翻译并以命名参数插值。</summary>
    protected string T(string key, params (string Name, object? Value)[] args) => Localization.T(key, args);

    /// <summary>翻译并以命名参数插值。</summary>
    protected string T(string key, IReadOnlyDictionary<string, object?> args) => Localization.T(key, args);

    /// <summary>复数翻译。</summary>
    protected string Plural(string key, long count, params object?[] args) => Localization.Plural(key, count, args);

    /// <summary>复数翻译（小数数量）。</summary>
    protected string Plural(string key, double count, params object?[] args) => Localization.Plural(key, count, args);

    /// <summary>复数翻译（decimal 数量）。</summary>
    protected string Plural(string key, decimal count, params object?[] args) => Localization.Plural(key, count, args);
}
