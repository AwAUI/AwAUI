using System;
using System.Collections.Generic;
using AwAUI.Tailwind.Merge;
using ClassPart = AwAUI.Tailwind.Merge.MergeConfig.ClassPart;

namespace AwAUI.Tailwind;

/// <summary>
/// 扩展 <see cref="TailwindMerger"/> 的默认配置：给主题刻度加值、登记自定义工具的类组与冲突关系（对应 tailwind-merge 的 <c>extendTailwindMerge</c>）。
/// </summary>
public sealed class TailwindMergeOptions
{
    internal MergeExtensions? Extensions { get; private set; }

    MergeExtensions Additions => Extensions ??= new MergeExtensions();

    /// <summary>类名前缀（与 <c>@import "tailwindcss" prefix(tw)</c> 对应）；带前缀的类名才参与合并。</summary>
    public string? Prefix { get; set; }

    /// <summary>结果缓存的容量（默认 2048，避免多组件页面频繁淘汰；0 表示不缓存）。</summary>
    public int CacheSize { get; set; } = 2048;

    /// <summary>给主题刻度（<c>color</c>、<c>text</c>、<c>radius</c>、<c>shadow</c> ...）追加具名值，例如自定义的 <c>text-2xs</c>。</summary>
    public TailwindMergeOptions AddThemeValues(string themeKey, params string[] values)
    {
        MergeExtensions.Append(Additions.Themes, themeKey, values);
        return this;
    }

    /// <summary>登记一个由固定类名组成的类组（同组的类名互相覆盖），例如自定义 <c>@utility</c>。</summary>
    public TailwindMergeOptions AddClassGroup(string groupId, params string[] classNames)
    {
        Additions.AddGroup(groupId, classNames);
        return this;
    }

    /// <summary>登记冲突：<paramref name="groupId"/> 出现时覆盖之前的 <paramref name="conflictingGroupIds"/>（如 <c>p</c> 覆盖 <c>px</c>）。</summary>
    public TailwindMergeOptions AddConflict(string groupId, params string[] conflictingGroupIds)
    {
        MergeExtensions.Append(Additions.Conflicts, groupId, conflictingGroupIds);
        return this;
    }
}

/// <summary>可与 <see cref="TailwindMerge.Cn(ClassValue[])"/> 一起使用的条件类名（<c>clsx</c> 风格）。</summary>
public readonly struct ClassValue
{
    /// <summary>类名文本；null 或空串被忽略。</summary>
    public readonly string? Value;

    ClassValue(string? value) => Value = value;

    /// <summary>字符串直接作为类名。</summary>
    public static implicit operator ClassValue(string? value) => new(value);

    /// <summary>条件成立时才加入。</summary>
    public static ClassValue When(bool condition, string? value) => new(condition ? value : null);
}

/// <summary>
/// tailwind-merge v3 语义的类名合并：后出现的类覆盖先出现的冲突类（<c>"px-2 py-1 p-3"</c> → <c>"p-3"</c>）。
/// 变体、<c>!</c> 与后缀修饰符（<c>/50</c>、<c>text-sm/6</c>）分别对待；任意值与任意属性按类组判定。
/// </summary>
/// <remarks>线程安全：配置构造后只读，结果缓存内部加锁。</remarks>
public sealed class TailwindMerger
{
    readonly MergeConfig _config;
    readonly string? _prefix;
    readonly int _cacheSize;
    readonly object _cacheGate = new();
    Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    Dictionary<string, string> _previousCache = new(StringComparer.Ordinal);
    Dictionary<(string, string), string> _pairCache = new();
    Dictionary<(string, string), string> _previousPairCache = new();

    /// <summary>默认配置（与 tailwind-merge v3.7 的 <c>twMerge</c> 相同）。</summary>
    public static TailwindMerger Default { get; } = new(new TailwindMergeOptions());

    /// <summary>用扩展后的配置创建合并器。</summary>
    public TailwindMerger(TailwindMergeOptions options)
    {
        if (options == null) throw new ArgumentNullException(nameof(options));
        _prefix = options.Prefix is { } prefix ? prefix + ":" : null;
        _cacheSize = Math.Max(0, options.CacheSize);
        _config = options.Extensions == null ? MergeConfig.Default : new MergeConfig(options.Extensions);
    }

    // ------------------------------------------------------------------
    // 公开 API
    // ------------------------------------------------------------------

    /// <summary>合并一个以空白分隔的类名列表。</summary>
    public string Merge(string? classList)
    {
        if (string.IsNullOrEmpty(classList)) return "";
        if (_cacheSize == 0) return MergeCore(classList!);
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(classList!, out var hit)) return hit;
            if (_previousCache.TryGetValue(classList!, out hit))
            {
                Store(classList!, hit);
                return hit;
            }
        }
        string result = MergeCore(classList!);
        lock (_cacheGate) Store(classList!, result);
        return result;
    }

    /// <summary>两段类名合并（组件默认类 + 调用方的 <c>Class</c>），命中缓存时不分配。</summary>
    public string Merge(string? first, string? second)
    {
        if (string.IsNullOrEmpty(first)) return Merge(second);
        if (string.IsNullOrEmpty(second)) return Merge(first);
        if (_cacheSize > 0)
        {
            lock (_cacheGate)
            {
                if (_pairCache.TryGetValue((first!, second!), out var hit)) return hit;
                if (_previousPairCache.TryGetValue((first!, second!), out hit))
                {
                    StorePair(first!, second!, hit);
                    return hit;
                }
            }
        }
        string result = Merge(first + " " + second);
        if (_cacheSize > 0)
        {
            lock (_cacheGate) StorePair(first!, second!, result);
        }
        return result;
    }

    // 合并不可结合：不能先消解前两段的冲突。只拼一次完整键，用栈上的字符直接查两代缓存。
    internal string MergeSegments(ReadOnlySpan<ClassValue> values)
    {
        string? first = null, second = null;
        int length = 0, count = 0;
        foreach (var item in values)
        {
            if (string.IsNullOrEmpty(item.Value)) continue;
            if (count == 0) first = item.Value;
            else if (count == 1) second = item.Value;
            length = checked(length + (count == 0 ? 0 : 1) + item.Value.Length);
            count++;
        }
        if (count <= 2) return Merge(first, second);
        if (length > 1024 || _cacheSize == 0) return Merge(string.Create(length, values, JoinSegments));

        Span<char> key = stackalloc char[length];
        JoinSegments(key, values);
        lock (_cacheGate)
        {
            if (_cache.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var hit)) return hit;
            if (_previousCache.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var stored, out hit))
            {
                Store(stored, hit);
                return hit;
            }
        }
        string text = key.ToString();
        string result = MergeCore(text);
        lock (_cacheGate) Store(text, result);
        return result;
    }

    static void JoinSegments(Span<char> destination, ReadOnlySpan<ClassValue> values)
    {
        int pos = 0;
        foreach (var item in values)
        {
            if (string.IsNullOrEmpty(item.Value)) continue;
            if (pos > 0) destination[pos++] = ' ';
            item.Value.AsSpan().CopyTo(destination.Slice(pos));
            pos += item.Value.Length;
        }
    }

    void StorePair(string first, string second, string value)
    {
        _pairCache[(first, second)] = value;
        if (_pairCache.Count > _cacheSize)
        {
            _previousPairCache = _pairCache;
            _pairCache = new Dictionary<(string, string), string>();
        }
    }

    void Store(string key, string value)
    {
        _cache[key] = value;
        if (_cache.Count > _cacheSize)
        {
            // 与 tailwind-merge 的 LRU 相同的两代缓存：满了就把当前代降为上一代
            _previousCache = _cache;
            _cache = new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    /// <summary>不经缓存的合并（移植自 tailwind-merge <c>mergeClassList</c>）。</summary>
    string MergeCore(string classList)
    {
        var inConflict = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<string>();
        // 冲突从右向左消解，直接逆向切词，无需再存一份完整的分词列表。
        int cursor = classList.Length;
        while (cursor > 0)
        {
            while (cursor > 0 && char.IsWhiteSpace(classList[cursor - 1])) cursor--;
            if (cursor == 0) break;
            int end = cursor;
            while (cursor > 0 && !char.IsWhiteSpace(classList[cursor - 1])) cursor--;
            string original = classList.Substring(cursor, end - cursor);
            var parsed = ParseClassName(original);
            if (parsed.IsExternal)
            {
                kept.Add(original);
                continue;
            }
            bool hasPostfix = parsed.PostfixPosition > 0;
            string? groupId;
            if (hasPostfix)
            {
                groupId = GetClassGroupId(parsed.BaseClassName.Substring(0, parsed.PostfixPosition));
                string? withPostfix = groupId != null && _config.PostfixLookups.Contains(groupId) ? GetClassGroupId(parsed.BaseClassName) : null;
                if (withPostfix != null && withPostfix != groupId)
                {
                    groupId = withPostfix;
                    hasPostfix = false;
                }
            }
            else groupId = GetClassGroupId(parsed.BaseClassName);

            if (groupId == null)
            {
                if (!hasPostfix)
                {
                    kept.Add(original);
                    continue;
                }
                groupId = GetClassGroupId(parsed.BaseClassName);
                if (groupId == null)
                {
                    kept.Add(original);
                    continue;
                }
                hasPostfix = false;
            }

            string variantModifier = parsed.Modifiers == null ? "" : parsed.Modifiers.Count == 1 ? parsed.Modifiers[0] : string.Join(":", SortModifiers(parsed.Modifiers));
            string modifierId = parsed.HasImportant ? variantModifier + "!" : variantModifier;
            string classId = modifierId + groupId;
            if (!inConflict.Add(classId)) continue;
            foreach (var g in GetConflictingGroups(groupId, hasPostfix)) inConflict.Add(modifierId + g);
            kept.Add(original);
        }
        kept.Reverse();
        return string.Join(" ", kept);
    }

    string[] GetConflictingGroups(string groupId, bool hasPostfix)
    {
        _config.Conflicts.TryGetValue(groupId, out var baseConflicts);
        if (hasPostfix && _config.ModifierConflicts.TryGetValue(groupId, out var modifierConflicts))
        {
            if (baseConflicts == null) return modifierConflicts;
            var merged = new string[baseConflicts.Length + modifierConflicts.Length];
            baseConflicts.CopyTo(merged, 0);
            modifierConflicts.CopyTo(merged, baseConflicts.Length);
            return merged;
        }
        return baseConflicts ?? Array.Empty<string>();
    }

    struct ParsedClassName
    {
        public List<string>? Modifiers;
        public bool HasImportant;
        public string BaseClassName;
        public int PostfixPosition;
        public bool IsExternal;
    }

    ParsedClassName ParseClassName(string className)
    {
        if (_prefix != null)
        {
            if (!className.StartsWith(_prefix, StringComparison.Ordinal)) return new ParsedClassName { BaseClassName = className, IsExternal = true };
            className = className.Substring(_prefix.Length);
        }
        // 超长类名不可能是 Tailwind 工具类；直接当作外部类，限制分段和校验的开销
        if (className.Length > CandidateScanner.MaxCandidateLength) return new ParsedClassName { BaseClassName = className, IsExternal = true };
        List<string>? modifiers = null;
        int bracketDepth = 0, parenDepth = 0, modifierStart = 0, postfix = -1;
        for (int i = 0; i < className.Length; i++)
        {
            char c = className[i];
            if (bracketDepth == 0 && parenDepth == 0)
            {
                if (c == ':')
                {
                    (modifiers ??= new()).Add(className.Substring(modifierStart, i - modifierStart));
                    modifierStart = i + 1;
                    continue;
                }
                if (c == '/')
                {
                    postfix = i;
                    continue;
                }
            }
            if (c == '[') bracketDepth++;
            else if (c == ']') bracketDepth--;
            else if (c == '(') parenDepth++;
            else if (c == ')') parenDepth--;
        }
        string withImportant = modifiers == null ? className : className.Substring(modifierStart);
        string baseName = withImportant;
        bool important = false;
        if (withImportant.EndsWith("!", StringComparison.Ordinal))
        {
            baseName = withImportant.Substring(0, withImportant.Length - 1);
            important = true;
        }
        else if (withImportant.StartsWith("!", StringComparison.Ordinal))
        {
            baseName = withImportant.Substring(1);
            important = true;
        }
        int postfixPosition = postfix > 0 && postfix > modifierStart ? postfix - modifierStart : 0;
        return new ParsedClassName { Modifiers = modifiers, HasImportant = important, BaseClassName = baseName, PostfixPosition = postfixPosition };
    }

    List<string> SortModifiers(List<string> modifiers)
    {
        var result = new List<string>(modifiers.Count);
        var segment = new List<string>();
        foreach (var m in modifiers)
        {
            bool sensitive = (m.Length > 0 && m[0] == '[') || _config.OrderSensitive.Contains(m);
            if (sensitive)
            {
                if (segment.Count > 0)
                {
                    segment.Sort(StringComparer.Ordinal);
                    result.AddRange(segment);
                    segment.Clear();
                }
                result.Add(m);
            }
            else segment.Add(m);
        }
        if (segment.Count > 0)
        {
            segment.Sort(StringComparer.Ordinal);
            result.AddRange(segment);
        }
        return result;
    }

    string? GetClassGroupId(string className)
    {
        if (className.Length >= 2 && className[0] == '[' && className[className.Length - 1] == ']')
        {
            int colon = className.IndexOf(':');
            if (colon <= 1) return null;
            return string.Concat("arbitrary..", className.AsSpan(1, colon - 1));
        }
        int start = className.StartsWith("-", StringComparison.Ordinal) ? 1 : 0;
        return GetGroupRecursive(className, start, _config.Root);
    }

    static string? GetGroupRecursive(string name, int start, ClassPart part)
    {
        // start == Length 仍有一个空段；只在越过末段时返回该节点的类组。
        if (start > name.Length) return part.GroupId;
        if (part.Next != null)
        {
            int end = name.IndexOf('-', start);
            if (end < 0) end = name.Length;
            var lookup = part.Next.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(name.AsSpan(start, end - start), out var next))
            {
                string? match = GetGroupRecursive(name, end + 1, next);
                if (match != null) return match;
            }
        }
        // 子树未命中时仍需用完整后缀匹配父节点的校验器（包括任意值内的 '-'）。
        if (part.Validators == null) return null;
        string rest = name.Substring(start);
        foreach (var v in part.Validators)
        {
            if (v.Value(rest)) return v.Key;
        }
        return null;
    }
}

/// <summary>
/// 组件代码使用的类名工具：<c>Cn</c> 条件拼接并按 tailwind-merge 语义消解冲突（shadcn/ui 的 <c>cn()</c>）。
/// 在 <c>.awaui</c> 中用 <c>@using static AwAUI.Tailwind.TailwindMerge</c> 后直接写 <c>Cn(...)</c>。
/// </summary>
public static class TailwindMerge
{
    /// <summary>合并一个类名列表（默认配置）。</summary>
    public static string Cn(string? classes) => TailwindMerger.Default.Merge(classes);

    /// <summary>合并两段类名：组件默认类在前、调用方的类在后（后者覆盖前者）。命中缓存时不分配。</summary>
    public static string Cn(string? first, string? second) => TailwindMerger.Default.Merge(first, second);

    /// <summary>合并三段类名。</summary>
    public static string Cn(string? first, string? second, string? third) =>
        TailwindMerger.Default.MergeSegments([first, second, third]);

    /// <summary>合并三段带条件的类名，避免创建参数数组。</summary>
    public static string Cn(ClassValue first, ClassValue second, ClassValue third) =>
        TailwindMerger.Default.MergeSegments([first, second, third]);

    /// <summary>合并四段类名，避免创建参数数组。</summary>
    public static string Cn(ClassValue first, ClassValue second, ClassValue third, ClassValue fourth) =>
        TailwindMerger.Default.MergeSegments([first, second, third, fourth]);

    /// <summary>合并任意多段（<c>null</c> / 空串 / 条件不成立的 <see cref="ClassValue"/> 被跳过）。</summary>
    public static string Cn(params ClassValue[] values) =>
        values == null || values.Length == 0 ? "" : TailwindMerger.Default.MergeSegments(values);
}
