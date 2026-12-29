using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Diagnostics.Inspection;
using AwAUI.UI.HotReload;

namespace AwAUI.UI;

/// <summary>
/// 组件或元素在源码中的定义区间（design/36「元素级 SourceLoc」）。行、列从 1 开始。
/// <see cref="EndLine"/> / <see cref="EndColumn"/> 是区间末尾（含）；为 0 表示没有区间信息，退化为单点位置。
/// </summary>
/// <remarks>
/// 该类型只依赖 BCL，供 <c>.awaui</c> 生成器在静态初始化或注册阶段直接构造，不引用 Roslyn。
/// </remarks>
public readonly struct ComponentSourceLocation : IEquatable<ComponentSourceLocation>
{
    /// <summary>用单点位置构造（没有结束位置）。</summary>
    public ComponentSourceLocation(string filePath, int line, int column)
        : this(filePath, line, column, 0, 0)
    {
    }

    /// <summary>用文件与起止位置构造。</summary>
    public ComponentSourceLocation(string filePath, int line, int column, int endLine, int endColumn)
    {
        FilePath = filePath ?? throw new ArgumentNullException(nameof(filePath));
        Line = line;
        Column = column;
        EndLine = endLine;
        EndColumn = endColumn;
    }

    /// <summary>源码文件路径（生成器一般写项目相对路径或绝对路径，由调用方约定）。</summary>
    public string FilePath { get; }

    /// <summary>起始行（从 1 开始）。</summary>
    public int Line { get; }

    /// <summary>起始列（从 1 开始）。</summary>
    public int Column { get; }

    /// <summary>结束行（含，从 1 开始）；0 表示只有单点位置。</summary>
    public int EndLine { get; }

    /// <summary>结束列（含，从 1 开始）；<see cref="EndLine"/> 为 0 时忽略。</summary>
    public int EndColumn { get; }

    /// <summary>实际有效的结束行；没有区间信息时回落到 <see cref="Line"/>。</summary>
    public int EffectiveEndLine => EndLine > 0 ? EndLine : Line;

    /// <summary>实际有效的结束列；没有区间信息时回落到 <see cref="Column"/>。</summary>
    public int EffectiveEndColumn => EndLine > 0 ? EndColumn : Column;

    /// <summary>位置 <paramref name="line"/>:<paramref name="column"/> 是否落在本区间内。</summary>
    public bool Contains(int line, int column)
    {
        if (line < Line || line > EffectiveEndLine) return false;
        if (line == Line && column < Column) return false;
        if (line == EffectiveEndLine && column > EffectiveEndColumn) return false;
        return true;
    }

    /// <summary>转换为诊断层的位置类型，保留文件与起止区间（DevTools 协议会带上 endLine / endColumn）。</summary>
    public SourceLocation ToSourceLocation() => new(FilePath, Line, Column, EndLine, EndColumn);

    public bool Equals(ComponentSourceLocation other) =>
        string.Equals(FilePath, other.FilePath, StringComparison.Ordinal) &&
        Line == other.Line &&
        Column == other.Column &&
        EndLine == other.EndLine &&
        EndColumn == other.EndColumn;

    public override bool Equals(object? obj) => obj is ComponentSourceLocation other && Equals(other);

    public override int GetHashCode() => HashCodeCompat.Combine(
        StringComparer.Ordinal.GetHashCode(FilePath), Line, Column,
        HashCodeCompat.Combine(EndLine, EndColumn));

    public override string ToString() =>
        EndLine > 0
            ? FilePath + ":" + Line + ":" + Column + "-" + EndLine + ":" + EndColumn
            : FilePath + ":" + Line + ":" + Column;

    public static bool operator ==(ComponentSourceLocation left, ComponentSourceLocation right) => left.Equals(right);

    public static bool operator !=(ComponentSourceLocation left, ComponentSourceLocation right) => !left.Equals(right);
}

/// <summary>
/// 实例级源码位置注册表（design/36「元素级 SourceLoc」）：生成的组件把自己的定义位置登记进来，
/// DevTools 再按组件或按「文件:行:列」反查，实现「这个元素来自哪个 .awaui 行」以及「跳到该行对应的元素」两个方向。
/// </summary>
/// <remarks>
/// <para>
/// 实例条目存放在 <see cref="ConditionalWeakTable{TKey,TValue}"/> 中，不延长组件/元素的寿命；对象被回收后条目自然消失。
/// 组件类型级的条目放在普通字典里（一个类型只有一份定义位置），直到 <see cref="Reset"/> 才清除。
/// </para>
/// <para>
/// 只有热重载特性开启（<see cref="HotReloadFeature.IsEnabled"/>，即 <c>dotnet watch</c> / IDE 调试器）时才收集；
/// Release / NativeAOT 下 <see cref="Register(Component,ComponentSourceLocation)"/> 直接返回，不分配也不占用内存。
/// </para>
/// <para>线程安全：可在静态初始化或任意线程登记；读取与反查同样任意线程可用。</para>
/// <para>
/// <b>⚠ 待完成（design/36）</b>：<c>CSharpEmitter</c> / <c>MarkupSourceGenerator</c> 目前尚未在生成代码中注入
/// <c>ComponentSourceMap.Register(...)</c> 调用，因此运行时所有 <c>source</c> 字段均为 null，DevTools 反查不工作。
/// 下一步需要在组件/元素构造路径上生成注册调用，或在此 API 稳定前标注 <c>[Experimental]</c>。
/// </para>
/// </remarks>
public static class ComponentSourceMap
{
    sealed class LocationBox
    {
        public readonly ComponentSourceLocation Value;
        public LocationBox(ComponentSourceLocation value) => Value = value;
    }

    static readonly object s_gate = new();
    static readonly ConditionalWeakTable<object, LocationBox> s_instances = new();
    static readonly ConcurrentDictionary<Type, ComponentSourceLocation> s_types = new();

    /// <summary>当前位置收集是否启用（与热重载开关一致）。</summary>
    public static bool IsEnabled => HotReloadFeature.IsEnabled;

    /// <summary>登记一个组件实例的定义位置；同一实例重复登记时覆盖旧值。</summary>
    public static void Register(Component component, ComponentSourceLocation location)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        RegisterInstance(component, location);
    }

    /// <summary>登记一个元素（<c>.awaui</c> 标签）的源码区间；同一元素重复登记时覆盖旧值。</summary>
    public static void Register(Element element, ComponentSourceLocation location)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        RegisterInstance(element, location);
    }

    /// <summary>登记一个组件类型的定义位置，作为该类型所有实例没有实例级条目时的回落值。</summary>
    public static void Register(Type componentType, ComponentSourceLocation location)
    {
        if (componentType is null) throw new ArgumentNullException(nameof(componentType));
        if (!HotReloadFeature.IsEnabled) return;
        s_types[componentType] = location;
    }

    static void RegisterInstance(object key, in ComponentSourceLocation location)
    {
        if (!HotReloadFeature.IsEnabled) return;
        // 使用不可变 LocationBox 配合 AddOrUpdate，消除跨线程无锁读取 24B struct 的撕裂风险
        lock (s_gate)
        {
            s_instances.AddOrUpdate(key, new LocationBox(location));
        }
    }

    /// <summary>移除一个实例（组件或元素）的源码位置；不存在时返回 false。</summary>
    public static bool Unregister(object key)
    {
        if (key is null) throw new ArgumentNullException(nameof(key));
        lock (s_gate) return s_instances.Remove(key);
    }

    /// <summary>
    /// 取组件或元素的源码位置：先查实例条目，元素没有时回落到它的 <see cref="Element.Owner"/>，
    /// 最后回落到组件类型的注册位置。找不到时返回 false。
    /// </summary>
    public static bool TryGetSourceLocation(object component, out ComponentSourceLocation location)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (s_instances.TryGetValue(component, out var box))
        {
            location = box.Value;
            return true;
        }
        if (component is Element element && element.Owner is { } owner && TryGetSourceLocation(owner, out location))
            return true;
        if (s_types.TryGetValue(component.GetType(), out location))
            return true;
        location = default;
        return false;
    }

    /// <summary>只查组件类型级的定义位置（不涉及实例条目）。</summary>
    public static bool TryGetTypeSourceLocation(Type componentType, out ComponentSourceLocation location)
    {
        if (componentType is null) throw new ArgumentNullException(nameof(componentType));
        return s_types.TryGetValue(componentType, out location);
    }

    /// <summary>
    /// 反查：找出覆盖 <paramref name="filePath"/>:<paramref name="line"/>:<paramref name="column"/> 的最深（区间最窄）条目。
    /// 返回的 <paramref name="target"/> 可能是 <see cref="Element"/>（精确到标签）或 <see cref="Component"/>（组件定义）。
    /// </summary>
    public static bool TryFindAtPosition(
        string filePath, int line, int column, out object target, out ComponentSourceLocation location) =>
        TryFind(filePath, line, column, elementsOnly: false, out target, out location);

    /// <summary>反查元素条目（忽略组件级条目），用于「跳到该行对应的元素」。</summary>
    public static bool TryFindElementAtPosition(
        string filePath, int line, int column, out Element element, out ComponentSourceLocation location)
    {
        if (TryFind(filePath, line, column, elementsOnly: true, out object target, out location))
        {
            element = (Element)target;
            return true;
        }
        element = null!;
        location = default;
        return false;
    }

    static bool TryFind(
        string filePath, int line, int column, bool elementsOnly,
        out object target, out ComponentSourceLocation location)
    {
        if (filePath is null) throw new ArgumentNullException(nameof(filePath));
        lock (s_gate)
        {
            object? bestTarget = null;
            ComponentSourceLocation best = default;
            foreach (var pair in s_instances)
            {
                if (elementsOnly && pair.Key is not Element) continue;
                var candidate = pair.Value.Value;
                if (!PathMatches(candidate.FilePath, filePath) || !candidate.Contains(line, column)) continue;
                if (bestTarget is null || IsNarrower(candidate, best))
                {
                    bestTarget = pair.Key;
                    best = candidate;
                }
            }
            target = bestTarget!;
            location = best;
            return bestTarget is not null;
        }
    }

    /// <summary>当前登记的条目数（包含已被回收但尚未清理的实例条目）。</summary>
    public static int Count
    {
        get
        {
            lock (s_gate)
            {
                int count = s_types.Count;
                foreach (var _ in s_instances) count++;
                return count;
            }
        }
    }

    /// <summary>清空所有实例与类型条目（测试、热重载会话结束或宿主重置时调用）。</summary>
    public static void Reset()
    {
        lock (s_gate)
        {
            s_instances.Clear();
            s_types.Clear();
        }
    }

    static bool PathMatches(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            char ca = a[i] == '\\' ? '/' : a[i];
            char cb = b[i] == '\\' ? '/' : b[i];
            if (char.ToUpperInvariant(ca) != char.ToUpperInvariant(cb)) return false;
        }
        return true;
    }

    static bool IsNarrower(in ComponentSourceLocation candidate, in ComponentSourceLocation current)
    {
        int lines = candidate.EffectiveEndLine - candidate.Line;
        int currentLines = current.EffectiveEndLine - current.Line;
        if (lines != currentLines) return lines < currentLines;
        return candidate.EffectiveEndColumn - candidate.Column < current.EffectiveEndColumn - current.Column;
    }
}
