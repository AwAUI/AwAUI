using System;
using System.Collections.Generic;
using System.Globalization;

namespace AwAUI.Localization;

/// <summary>
/// 传给 <see cref="LocalizationFormatter"/> 的插值参数：位置参数（<c>{0}</c>）、命名参数（<c>{name}</c>）与复数数量。
/// 值类型，构造零额外分配。
/// </summary>
public readonly struct LocalizationArguments
{
    /// <summary>创建参数集合。</summary>
    public LocalizationArguments(IReadOnlyList<object?>? positional, IReadOnlyDictionary<string, object?>? named = null, object? pluralCount = null, bool isPluralBranch = false)
    {
        Positional = positional;
        Named = named;
        PluralCount = pluralCount;
        IsPluralBranch = isPluralBranch;
    }

    /// <summary>空参数。</summary>
    public static LocalizationArguments Empty => default;

    /// <summary>位置参数（<c>{0}</c>、<c>{1}</c> ...）。</summary>
    public IReadOnlyList<object?>? Positional { get; }

    /// <summary>命名参数（<c>{name}</c>）。</summary>
    public IReadOnlyDictionary<string, object?>? Named { get; }

    /// <summary>
    /// 复数数量（由 <see cref="LocalizationManager.Plural(string, long, object?[])"/> 等传入）：
    /// 没有同名命名参数时，模板中的 <c>{count}</c> 解析为它。
    /// </summary>
    public object? PluralCount { get; }

    /// <summary>
    /// 模板本身是目录复数条目选出的某个形式：此时模板顶层的 <c>#</c> 被替换为 <see cref="PluralCount"/>（与 ICU 复数分支一致）。
    /// </summary>
    public bool IsPluralBranch { get; }

    /// <summary>是否没有任何参数。</summary>
    public bool IsEmpty => (Positional is null || Positional.Count == 0) && (Named is null || Named.Count == 0) && PluralCount is null;

    /// <summary>由位置参数创建。</summary>
    public static LocalizationArguments FromPositional(params object?[]? args) => new(args);

    /// <summary>由命名参数创建。</summary>
    public static LocalizationArguments FromNamed(IReadOnlyDictionary<string, object?>? args) => new(null, args);

    /// <summary>由 <c>(名称, 值)</c> 元组创建命名参数。</summary>
    public static LocalizationArguments FromNamed(params (string Name, object? Value)[]? args)
    {
        if (args is null || args.Length == 0) return default;
        var map = new Dictionary<string, object?>(args.Length, StringComparer.Ordinal);
        foreach (var (name, value) in args) map[name] = value;
        return new LocalizationArguments(null, map);
    }

    /// <summary>返回附带复数数量的副本。</summary>
    public LocalizationArguments WithPluralCount(object? count, bool isPluralBranch) => new(Positional, Named, count, isPluralBranch);

    /// <summary>
    /// 按名称取参数：先查命名参数；名称为非负整数时查位置参数；名称为 <c>count</c> 时回退到 <see cref="PluralCount"/>。
    /// </summary>
    public bool TryGetValue(string name, out object? value)
    {
        if (Named is { } named && named.TryGetValue(name, out value)) return true;
        if (Positional is { } pos && name.Length > 0 && name.Length <= 9 && IsDigits(name)
            && int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int index)
            && index < pos.Count)
        {
            value = pos[index];
            return true;
        }
        if (PluralCount is not null && string.Equals(name, "count", StringComparison.Ordinal))
        {
            value = PluralCount;
            return true;
        }
        value = null;
        return false;
    }

    static bool IsDigits(string s)
    {
        foreach (char c in s)
            if (c is < '0' or > '9') return false;
        return true;
    }
}
