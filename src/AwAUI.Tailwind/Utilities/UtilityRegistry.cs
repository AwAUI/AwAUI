using System;
using System.Collections.Generic;
using AwAUI.Tailwind.Ast;
using AwAUI.Tailwind.Candidates;

namespace AwAUI.Tailwind.Compilation;

internal enum UtilityKind : byte
{
    Static,
    Functional,
}

/// <summary>工具的生成函数：返回声明 / 嵌套规则；返回 null 表示该候选不由此工具处理。</summary>
internal delegate List<AstNode>? UtilityCompileFn(Candidate candidate);

/// <summary>
/// 工具的轻量元数据（供 IDE 内省：补全取值、判断负数/分数/透明度等），不含任何反射信息，
/// 可在 NativeAOT 下安全枚举。
/// </summary>
internal sealed class UtilityMetadata
{
    /// <summary>该工具接受的主题命名空间（如 <c>--color</c>、<c>--spacing</c>）。</summary>
    public string[] ThemeKeys = Array.Empty<string>();

    /// <summary>是否支持负值（<c>-mt-4</c>）。</summary>
    public bool SupportsNegative;

    /// <summary>是否支持分数（<c>w-1/2</c>）。</summary>
    public bool SupportsFractions;

    /// <summary>是否接受裸数值（<c>grid-cols-3</c>、<c>p-4</c>）。</summary>
    public bool HasBareValue;

    /// <summary>颜色工具：取值后可跟透明度修饰（<c>/50</c>）。</summary>
    public bool SupportsOpacity;

    /// <summary>注册时显式声明的静态取值（保持注册顺序）。</summary>
    public List<string>? StaticValueNames;
}

internal sealed class UtilityEntry
{
    public UtilityKind Kind;
    public UtilityCompileFn CompileFn = null!;
}

/// <summary>工具注册表（移植自 Tailwind <c>Utilities</c>）。同一根可以同时注册静态与函数式实现。</summary>
internal sealed class UtilityRegistry
{
    readonly Dictionary<string, List<UtilityEntry>> _utilities = new(StringComparer.Ordinal);
    readonly List<string> _order = new();
    readonly Dictionary<string, UtilityMetadata> _metadata = new(StringComparer.Ordinal);

    public void Static(string name, Func<List<AstNode>> compileFn)
    {
        GetOrCreate(name).Add(new UtilityEntry { Kind = UtilityKind.Static, CompileFn = _ => compileFn() });
    }

    public void Functional(string name, UtilityCompileFn compileFn)
    {
        GetOrCreate(name).Add(new UtilityEntry { Kind = UtilityKind.Functional, CompileFn = compileFn });
    }

    List<UtilityEntry> GetOrCreate(string name)
    {
        if (!_utilities.TryGetValue(name, out var list))
        {
            list = new List<UtilityEntry>(1);
            _utilities[name] = list;
            _order.Add(name);
        }
        return list;
    }

    public bool Has(string name, UtilityKind kind)
    {
        if (!_utilities.TryGetValue(name, out var list)) return false;
        foreach (var e in list)
        {
            if (e.Kind == kind) return true;
        }
        return false;
    }

    public List<UtilityEntry> Get(string name) => _utilities.TryGetValue(name, out var list) ? list : s_empty;

    public IEnumerable<string> Keys(UtilityKind kind)
    {
        foreach (var kv in _utilities)
        {
            foreach (var e in kv.Value)
            {
                if (e.Kind == kind)
                {
                    yield return kv.Key;
                    break;
                }
            }
        }
    }

    /// <summary>按注册顺序枚举全部工具根（连同负值形式），供 IDE 补全与近似匹配使用。</summary>
    public IReadOnlyList<string> Names => _order;

    /// <summary>登记（或合并）工具根的元数据；根未注册时忽略。</summary>
    public void SetMetadata(string name, UtilityMetadata meta)
    {
        if (meta == null || !_utilities.ContainsKey(name)) return;
        if (!_metadata.TryGetValue(name, out var existing))
        {
            _metadata[name] = meta;
            return;
        }
        existing.SupportsNegative |= meta.SupportsNegative;
        existing.SupportsFractions |= meta.SupportsFractions;
        existing.HasBareValue |= meta.HasBareValue;
        existing.SupportsOpacity |= meta.SupportsOpacity;
        if (meta.ThemeKeys.Length > 0) existing.ThemeKeys = MergeKeys(existing.ThemeKeys, meta.ThemeKeys);
        if (meta.StaticValueNames != null)
        {
            existing.StaticValueNames ??= new List<string>();
            foreach (var v in meta.StaticValueNames)
            {
                if (!existing.StaticValueNames.Contains(v)) existing.StaticValueNames.Add(v);
            }
        }
    }

    /// <summary>取工具根元数据；未登记时返回 null。</summary>
    public UtilityMetadata? GetMetadata(string name)
        => _metadata.TryGetValue(name, out var meta) ? meta : null;

    static string[] MergeKeys(string[] left, string[] right)
    {
        var result = new List<string>(left.Length + right.Length);
        foreach (var k in left) result.Add(k);
        foreach (var k in right)
        {
            if (!result.Contains(k)) result.Add(k);
        }
        return result.ToArray();
    }

    static readonly List<UtilityEntry> s_empty = new(0);
}
