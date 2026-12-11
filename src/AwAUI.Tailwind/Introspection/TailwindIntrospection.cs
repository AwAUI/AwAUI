using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Tailwind.Candidates;
using AwAUI.Tailwind.Compilation;
using AwAUI.Tailwind.Theming;

namespace AwAUI.Tailwind;

/// <summary>候选补全的种类。</summary>
public enum TailwindCompletionKind : byte
{
    /// <summary>工具类根或带值的工具类（<c>flex</c>、<c>bg-red-500</c>）。</summary>
    Utility,

    /// <summary>变体（<c>hover:</c>、<c>dark:</c>、<c>group-focus:</c>）。</summary>
    Variant,

    /// <summary>透明度等修饰值（<c>bg-red-500/50</c> 中的 <c>/50</c>）。</summary>
    Modifier,

    /// <summary>任意值占位（<c>[...]</c>）。</summary>
    Arbitrary,
}

/// <summary>一条候选补全结果。</summary>
public sealed class TailwindCompletion
{
    internal TailwindCompletion(string text, TailwindCompletionKind kind, int rank, string description)
    {
        Text = text;
        Kind = kind;
        Rank = rank;
        Description = description;
    }

    /// <summary>可直接插入的完整候选（已包含变体前缀）。</summary>
    public string Text { get; }

    /// <summary>补全种类。</summary>
    public TailwindCompletionKind Kind { get; }

    /// <summary>排序权重：数值越小越靠前（工具类 → 变体 → 修饰值）。</summary>
    public int Rank { get; }

    /// <summary>中文说明。</summary>
    public string Description { get; }
}

/// <summary>一条 CSS 声明。</summary>
public sealed class TailwindDeclaration
{
    internal TailwindDeclaration(string property, string value)
    {
        Property = property;
        Value = value;
    }

    /// <summary>属性名。</summary>
    public string Property { get; }

    /// <summary>属性值（保持生成时的写法，可能含 <c>var(--x)</c>）。</summary>
    public string Value { get; }
}

/// <summary>由候选解析出的 sRGB 颜色。</summary>
public sealed class TailwindResolvedColor
{
    internal TailwindResolvedColor(string property, string sourceValue, RgbaColor rgba)
    {
        Property = property;
        SourceValue = sourceValue;
        R = rgba.ByteR;
        G = rgba.ByteG;
        B = rgba.ByteB;
        A = rgba.ByteA;
    }

    /// <summary>产生该颜色的属性（如 <c>background-color</c>）。</summary>
    public string Property { get; }

    /// <summary>原始值（可能含 <c>var(--x)</c>）。</summary>
    public string SourceValue { get; }

    /// <summary>sRGB 红分量（0–255）。</summary>
    public byte R { get; }

    /// <summary>sRGB 绿分量（0–255）。</summary>
    public byte G { get; }

    /// <summary>sRGB 蓝分量（0–255）。</summary>
    public byte B { get; }

    /// <summary>alpha 分量（0–255，255 表示不透明）。</summary>
    public byte A { get; }

    /// <summary><c>#RRGGBB</c>（非不透明时追加 <c>AA</c>）。</summary>
    public string Hex
    {
        get
        {
            string hex = "#" + R.ToString("X2", CultureInfo.InvariantCulture)
                + G.ToString("X2", CultureInfo.InvariantCulture)
                + B.ToString("X2", CultureInfo.InvariantCulture);
            return A == 255 ? hex : hex + A.ToString("X2", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>CSS <c>rgb()</c> / <c>rgba()</c> 写法。</summary>
    public string Css => A == 255
        ? "rgb(" + R + ", " + G + ", " + B + ")"
        : "rgba(" + R + ", " + G + ", " + B + ", " + Math.Round(A / 255.0, 3).ToString(CultureInfo.InvariantCulture) + ")";
}

/// <summary>候选解释结果。</summary>
public sealed class TailwindExplanation
{
    internal TailwindExplanation(
        string candidate,
        bool isKnown,
        string? css,
        IReadOnlyList<TailwindDeclaration> declarations,
        IReadOnlyList<TailwindResolvedColor> colors,
        string description,
        IReadOnlyList<string> suggestions)
    {
        Candidate = candidate;
        IsKnown = isKnown;
        Css = css;
        Declarations = declarations;
        Colors = colors;
        Description = description;
        Suggestions = suggestions;
    }

    /// <summary>被解释的候选。</summary>
    public string Candidate { get; }

    /// <summary>是否为编译器能识别的候选。</summary>
    public bool IsKnown { get; }

    /// <summary>生成的 CSS 文本；未知时为 null。</summary>
    public string? Css { get; }

    /// <summary>生成的全部声明。</summary>
    public IReadOnlyList<TailwindDeclaration> Declarations { get; }

    /// <summary>解析出的颜色（仅颜色属性，且可转为 sRGB 时）。</summary>
    public IReadOnlyList<TailwindResolvedColor> Colors { get; }

    /// <summary>中文说明。</summary>
    public string Description { get; }

    /// <summary>未知候选的最接近候选；已知时为空。</summary>
    public IReadOnlyList<string> Suggestions { get; }
}

/// <summary>一组冲突类名及建议保留的类名。</summary>
public sealed class TailwindConflictGroup
{
    internal TailwindConflictGroup(IReadOnlyList<string> classes, string survivingClass, string reason)
    {
        Classes = classes;
        SurvivingClass = survivingClass;
        Reason = reason;
    }

    /// <summary>互相冲突的类名（按原顺序）。</summary>
    public IReadOnlyList<string> Classes { get; }

    /// <summary>建议保留的类名（原列表中最靠后、按 Tailwind 合并规则胜出的那个）。</summary>
    public string SurvivingClass { get; }

    /// <summary>中文说明。</summary>
    public string Reason { get; }
}

/// <summary>
/// <see cref="TailwindCompiler"/> 的内省门面：为 IDE 语言服务提供候选补全、生成 CSS 解释、
/// 冲突检测与 Tailwind v4 规范化排序。所有元数据来自编译器已加载的样式表，因此自定义
/// <c>@theme</c> / <c>@utility</c> / <c>@custom-variant</c> 无需编辑器额外配置即可参与补全。
/// </summary>
/// <remarks>
/// 注册表元数据在创建时一次性构建，枚举过程不使用反射，NativeAOT 安全；单次补全只分配命中的结果。
/// 公开成员内部沿用编译器的锁，可从多个线程调用。
/// </remarks>
public sealed class TailwindIntrospection
{
    const int DefaultCompletionLimit = 500;

    readonly TailwindCompiler _compiler;
    readonly DesignSystem _design;

    internal TailwindIntrospection(TailwindCompiler compiler, DesignSystem design)
    {
        _compiler = compiler;
        _design = design;
    }

    // ------------------------------------------------------------------
    // 1. 补全
    // ------------------------------------------------------------------

    /// <summary>
    /// 按前缀补全候选：先工具类（含主题取值、间距刻度、分数、负值），再变体，最后修饰值。
    /// <paramref name="prefix"/> 为空或空白时返回空列表。
    /// </summary>
    public IReadOnlyList<TailwindCompletion> CompleteCandidate(string? prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) return Array.Empty<TailwindCompletion>();
        prefix = prefix!.Trim();
        lock (_compiler.SyncRoot)
        {
            var results = new List<TailwindCompletion>(64);

            int colon = LastTopLevelColon(prefix);
            string stem = colon >= 0 ? prefix.Substring(0, colon + 1) : "";
            string tail = colon >= 0 ? prefix.Substring(colon + 1) : prefix;

            AddUtilityCompletions(tail, stem, results);
            AddVariantCompletions(tail, stem, results);

            SortAndDedupe(results);
            if (results.Count > DefaultCompletionLimit) results.RemoveRange(DefaultCompletionLimit, results.Count - DefaultCompletionLimit);
            return results;
        }
    }

    void AddUtilityCompletions(string tail, string stem, List<TailwindCompletion> results)
    {
        if (tail.Length > 0 && tail[0] == '[')
        {
            results.Add(new TailwindCompletion(stem + "[...]", TailwindCompletionKind.Arbitrary, 3, "任意值候选"));
            return;
        }

        var utilities = _design.Utilities;
        var names = utilities.Names;
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            bool isStatic = utilities.Has(name, UtilityKind.Static);
            bool isFunctional = utilities.Has(name, UtilityKind.Functional);

            if (isStatic && name.StartsWith(tail, StringComparison.Ordinal))
                results.Add(new TailwindCompletion(stem + name, TailwindCompletionKind.Utility, 0, "工具类"));

            if (!isFunctional) continue;

            if (tail.Length == 0)
            {
                // 变体后直接补全：给出工具根 + "-"，避免展开整个取值空间。
                results.Add(new TailwindCompletion(stem + name + "-", TailwindCompletionKind.Utility, 0, "工具类"));
                continue;
            }

            if (tail.StartsWith(name + "-", StringComparison.Ordinal))
            {
                string valuePrefix = tail.Substring(name.Length + 1);
                AddValueCompletions(name, valuePrefix, utilities.GetMetadata(name), stem, results);
            }
            else if (name.StartsWith(tail, StringComparison.Ordinal))
            {
                results.Add(new TailwindCompletion(stem + name + "-", TailwindCompletionKind.Utility, 0, "工具类"));
            }
        }

    }

    void AddValueCompletions(string root, string valuePrefix, UtilityMetadata? meta, string stem, List<TailwindCompletion> results)
    {
        string baseText = stem + root + "-";

        // 透明度修饰：bg-red-500/ 之后补 /0 … /100。
        if (meta != null && meta.SupportsOpacity && valuePrefix.Length > 0 && valuePrefix[valuePrefix.Length - 1] == '/')
        {
            string colorPart = valuePrefix.Substring(0, valuePrefix.Length - 1);
            for (int i = 0; i < s_opacity.Length; i++)
                results.Add(new TailwindCompletion(baseText + colorPart + "/" + s_opacity[i], TailwindCompletionKind.Modifier, 2, "透明度"));
            return;
        }

        if (meta == null)
        {
            results.Add(new TailwindCompletion(baseText + "[...]", TailwindCompletionKind.Arbitrary, 3, "任意值"));
            return;
        }

        if (meta.StaticValueNames != null)
        {
            foreach (var v in meta.StaticValueNames)
            {
                if (v != null && v.StartsWith(valuePrefix, StringComparison.Ordinal))
                    results.Add(new TailwindCompletion(baseText + v, TailwindCompletionKind.Utility, 0, "工具类取值"));
            }
        }

        for (int k = 0; k < meta.ThemeKeys.Length; k++)
        {
            string ns = meta.ThemeKeys[k];
            if (ns.Length == 0) continue;
            var entries = _design.Theme.Namespace(ns);
            for (int e = 0; e < entries.Count; e++)
            {
                string? key = entries[e].Key;
                if (string.IsNullOrEmpty(key)) continue;
                // 跳过 --text-sm--line-height 这类子键：它们不是独立的候选取值。
                if (key!.IndexOf("--", StringComparison.Ordinal) >= 0) continue;
                if (key.StartsWith(valuePrefix, StringComparison.Ordinal))
                    results.Add(new TailwindCompletion(baseText + key, TailwindCompletionKind.Utility, 0, "主题取值"));
            }
        }

        if (meta.HasBareValue && StartsWithDigitOrEmpty(valuePrefix))
        {
            bool spacing = Contains(meta.ThemeKeys, "--spacing");
            var scale = spacing ? s_spacingScale : s_intScale;
            for (int i = 0; i < scale.Length; i++)
            {
                if (scale[i].StartsWith(valuePrefix, StringComparison.Ordinal))
                    results.Add(new TailwindCompletion(baseText + scale[i], TailwindCompletionKind.Utility, 0, spacing ? "间距刻度" : "整数取值"));
            }
        }

        if (meta.SupportsFractions)
        {
            for (int i = 0; i < s_fractions.Length; i++)
            {
                if (s_fractions[i].StartsWith(valuePrefix, StringComparison.Ordinal))
                    results.Add(new TailwindCompletion(baseText + s_fractions[i], TailwindCompletionKind.Utility, 0, "分数"));
            }
        }

        if (meta.SupportsNegative && valuePrefix.Length == 0 && root.Length > 0 && root[0] != '-')
        {
            // 正值根也提示负值形式（注册表另有 "-root" 根，去重后只保留一份）。
            results.Add(new TailwindCompletion(stem + "-" + root + "-", TailwindCompletionKind.Utility, 0, "负值"));
        }
    }

    void AddVariantCompletions(string tail, string stem, List<TailwindCompletion> results)
    {
        var variants = _design.Variants;

        if (tail.Length > 0 && tail[0] == '[')
        {
            results.Add(new TailwindCompletion(stem + "[...]", TailwindCompletionKind.Arbitrary, 3, "任意变体"));
            return;
        }

        // 复合变体：group-* / peer-* / not-* / has-* / in-*，按注册表推断可复合的内层变体。
        for (int c = 0; c < s_compounds.Length; c++)
        {
            string compound = s_compounds[c];
            bool matchesCompound = tail.StartsWith(compound, StringComparison.Ordinal);
            if (!matchesCompound && !(tail.Length > 0 && compound.StartsWith(tail, StringComparison.Ordinal))) continue;
            if (tail.Length < compound.Length)
            {
                results.Add(new TailwindCompletion(stem + compound + "-", TailwindCompletionKind.Variant, 1, "复合变体"));
                continue;
            }
            string innerPrefix = tail.Length > compound.Length && tail[compound.Length] == '-'
                ? tail.Substring(compound.Length + 1)
                : (tail.Length > compound.Length ? tail.Substring(compound.Length) : "");
            var keys = variants.Keys;
            for (int i = 0; i < keys.Count; i++)
            {
                string inner = keys[i];
                if (inner.Length == 0) continue;
                if (!inner.StartsWith(innerPrefix, StringComparison.Ordinal)) continue;
                if (inner == compound) continue;
                if (!variants.CompoundsWith(compound, inner)) continue;
                results.Add(new TailwindCompletion(stem + compound + "-" + inner + ":", TailwindCompletionKind.Variant, 1, "变体"));
            }
        }

        var all = variants.Keys;
        for (int i = 0; i < all.Count; i++)
        {
            string name = all[i];
            if (name.Length == 0 || !name.StartsWith(tail, StringComparison.Ordinal)) continue;
            var kind = variants.Kind(name);
            if (kind == VariantKind.Static)
                results.Add(new TailwindCompletion(stem + name + ":", TailwindCompletionKind.Variant, 1, "变体"));
            else if (kind == VariantKind.Functional)
                results.Add(new TailwindCompletion(stem + name + "-", TailwindCompletionKind.Variant, 1, "变体（需要取值）"));
            else if (kind == VariantKind.Compound)
                results.Add(new TailwindCompletion(stem + name + "-", TailwindCompletionKind.Variant, 1, "复合变体"));
        }
    }

    // ------------------------------------------------------------------
    // 2. 解释
    // ------------------------------------------------------------------

    /// <summary>
    /// 解释一个候选：返回生成的 CSS、声明、可解析的 sRGB 颜色与中文说明。
    /// 未知候选返回 <see cref="TailwindExplanation.IsKnown"/> 为 false 的结果，并在
    /// <see cref="TailwindExplanation.Suggestions"/> 中给出基于编辑距离的最接近候选。
    /// </summary>
    public TailwindExplanation ExplainCandidate(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return new TailwindExplanation(candidate ?? "", false, null, Array.Empty<TailwindDeclaration>(), Array.Empty<TailwindResolvedColor>(), "空类名。", Array.Empty<string>());
        candidate = candidate!.Trim();
        lock (_compiler.SyncRoot)
        {
            string? css = _compiler.CandidateToCss(candidate);
            if (css == null)
            {
                var suggestions = Suggest(candidate, 5);
                string desc = suggestions.Count == 0
                    ? "未识别的 Tailwind 类名。"
                    : "未识别的 Tailwind 类名；最接近：" + string.Join("、", suggestions) + "。";
                return new TailwindExplanation(candidate, false, null, Array.Empty<TailwindDeclaration>(), Array.Empty<TailwindResolvedColor>(), desc, suggestions);
            }

            var declarations = ExtractDeclarations(css);
            var colors = new List<TailwindResolvedColor>(declarations.Count);
            for (int i = 0; i < declarations.Count; i++)
            {
                var d = declarations[i];
                if (!IsColorProperty(d.Property)) continue;
                if (ColorResolver.TryResolve(_design.Theme, d.Value, out var rgba))
                    colors.Add(new TailwindResolvedColor(d.Property, d.Value, rgba));
            }

            string description = BuildDescription(candidate, declarations, colors);
            return new TailwindExplanation(candidate, true, css, declarations, colors, description, Array.Empty<string>());
        }
    }

    // ------------------------------------------------------------------
    // 3. 冲突
    // ------------------------------------------------------------------

    /// <summary>
    /// 找出互相冲突的类名分组（与 <see cref="TailwindMerger"/> 的默认配置一致），并给出建议保留的类名。
    /// 变体不同的类名不会被视为冲突。
    /// </summary>
    public IReadOnlyList<TailwindConflictGroup> FindConflicts(IEnumerable<string>? classes)
    {
        var list = NormalizeDistinct(classes);
        if (list.Count < 2) return Array.Empty<TailwindConflictGroup>();

        var merger = TailwindMerger.Default;
        int n = list.Count;

        // 先对全量类名做一次合并，确定最终存活集合。
        // 注意：不能只依赖逐对 union-find——那样会把「都被 p-4 覆盖」的 px-2 / py-2
        // 传递合并进同一组，错误地报告两者之间存在冲突。
        string fullMerged = merger.Merge(string.Join(" ", list));
        var survivingSet = new HashSet<string>(SplitWhitespace(fullMerged), StringComparer.Ordinal);

        // 对每个被丢弃的类，在存活类里找直接覆盖它的那一个（取下标最大者，即最后出现者）。
        var byWinner = new Dictionary<int, List<int>>();
        for (int i = 0; i < n; i++)
        {
            if (survivingSet.Contains(list[i])) continue;
            int winner = -1;
            for (int j = 0; j < n; j++)
            {
                if (j == i || !survivingSet.Contains(list[j])) continue;
                string merged = merger.Merge(list[i] + " " + list[j]);
                var kept = SplitWhitespace(merged);
                if (!Contains(kept, list[i]) && Contains(kept, list[j]))
                {
                    if (winner < 0 || j > winner) winner = j;
                }
            }
            if (winner < 0) continue;
            if (!byWinner.TryGetValue(winner, out var bucket))
                byWinner[winner] = bucket = new List<int>();
            bucket.Add(i);
        }

        var result = new List<TailwindConflictGroup>();
        foreach (var entry in byWinner)
        {
            int winnerIdx = entry.Key;
            var droppedIdxs = entry.Value;
            var names = new List<string>(droppedIdxs.Count + 1);
            for (int k = 0; k < droppedIdxs.Count; k++) names.Add(list[droppedIdxs[k]]);
            names.Add(list[winnerIdx]);
            names.Sort((a, b) => IndexOf(list, a).CompareTo(IndexOf(list, b)));
            string survivingName = list[winnerIdx];
            string reason = "后出现的 `" + survivingName + "` 按 Tailwind 冲突消解规则胜出，前面的类名被覆盖。";
            result.Add(new TailwindConflictGroup(names, survivingName, reason));
        }

        result.Sort((a, b) => IndexOf(list, a.Classes[0]).CompareTo(IndexOf(list, b.Classes[0])));
        return result;
    }

    // ------------------------------------------------------------------
    // 4. 排序
    // ------------------------------------------------------------------

    /// <summary>
    /// 按 Tailwind v4 规范排序（基础工具类在前、变体类在后；同组内按属性顺序）。相等键保持原有相对顺序，
    /// 未知类名追加在末尾并保持原有顺序。
    /// </summary>
    public IReadOnlyList<string> SortClasses(IEnumerable<string>? classes)
    {
        var list = NormalizeKeepDuplicates(classes);
        if (list.Count < 2) return list;

        var unique = new List<string>(list.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < list.Count; i++)
        {
            if (seen.Add(list[i])) unique.Add(list[i]);
        }

        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        lock (_compiler.SyncRoot)
        {
            try
            {
                _design.TrimCaches();
                var compiled = CandidateCompiler.CompileCandidates(unique, _design);
                int order = 0;
                for (int i = 0; i < compiled.AstNodes.Count; i++)
                {
                    string candidate = compiled.Sorting[compiled.AstNodes[i]].Candidate;
                    if (!rank.ContainsKey(candidate)) rank[candidate] = order++;
                }
            }
            catch (TailwindException)
            {
                rank.Clear();
            }
        }

        var indexed = new List<(string Value, int Index)>(list.Count);
        for (int i = 0; i < list.Count; i++) indexed.Add((list[i], i));
        Sorting.StableSort(indexed, (a, b) =>
        {
            int ra = rank.TryGetValue(a.Value, out var va) ? va : int.MaxValue;
            int rb = rank.TryGetValue(b.Value, out var vb) ? vb : int.MaxValue;
            if (ra != rb) return ra - rb;
            return a.Index - b.Index;
        });

        var sorted = new List<string>(list.Count);
        for (int i = 0; i < indexed.Count; i++) sorted.Add(indexed[i].Value);
        return sorted;
    }

    // ------------------------------------------------------------------
    // 说明与近似匹配
    // ------------------------------------------------------------------

    static string BuildDescription(string candidate, IReadOnlyList<TailwindDeclaration> declarations, IReadOnlyList<TailwindResolvedColor> colors)
    {
        string head = candidate.IndexOf(':') >= 0 ? "在变体条件下，" : "";
        if (declarations.Count == 0) return head + "没有生成任何声明。";

        string property = declarations[0].Property;
        string cn = PropertyDescription(property);
        var sb = new StringBuilder();
        sb.Append(head).Append("设置").Append(cn).Append("（").Append(property).Append("）。");
        if (declarations.Count > 1) sb.Append("共生成 ").Append(declarations.Count).Append(" 条声明。");
        if (colors.Count > 0)
        {
            sb.Append(" 颜色：");
            for (int i = 0; i < colors.Count; i++)
            {
                if (i > 0) sb.Append("、");
                sb.Append(colors[i].Hex);
            }
            sb.Append("。");
        }
        return sb.ToString();
    }

    static string PropertyDescription(string property)
    {
        switch (property)
        {
            case "background-color": return "背景颜色";
            case "color": return "文字颜色";
            case "background-image": return "背景图像或渐变";
            case "display": return "显示方式";
            case "width": return "宽度";
            case "height": return "高度";
            case "font-size": return "字号";
            case "line-height": return "行高";
            case "font-weight": return "字重";
            case "font-family": return "字体";
            case "padding": return "内边距";
            case "margin": return "外边距";
            case "gap": return "间距";
            case "column-gap": return "列间距";
            case "row-gap": return "行间距";
            case "border-color": return "边框颜色";
            case "border-width": return "边框宽度";
            case "border-radius": return "圆角";
            case "grid-template-columns": return "网格列";
            case "grid-template-rows": return "网格行";
            case "flex-direction": return "弹性方向";
            case "align-items": return "交叉轴对齐";
            case "justify-content": return "主轴对齐";
            case "opacity": return "不透明度";
            case "fill": return "填充颜色";
            case "stroke": return "描边颜色";
            case "box-shadow": return "阴影";
            case "transform": return "变换";
            default: return property;
        }
    }

    List<string> Suggest(string candidate, int max)
    {
        string root = RootOfCandidate(candidate);
        if (root.Length == 0) return new List<string>();

        var scored = new List<(int Distance, string Name)>();
        int limit = root.Length / 3 + 1;
        if (limit < 1) limit = 1;
        if (limit > 3) limit = 3;

        CollectSuggestions(_design.Utilities.Names, root, limit, scored);
        CollectSuggestions(_design.Variants.Keys, root, limit, scored);

        scored.Sort((a, b) =>
        {
            int c = a.Distance.CompareTo(b.Distance);
            return c != 0 ? c : string.CompareOrdinal(a.Name, b.Name);
        });

        var result = new List<string>(max);
        for (int i = 0; i < scored.Count && result.Count < max; i++)
        {
            if (!result.Contains(scored[i].Name)) result.Add(scored[i].Name);
        }
        return result;
    }

    static void CollectSuggestions(IReadOnlyList<string> names, string root, int limit, List<(int, string)> scored)
    {
        for (int i = 0; i < names.Count; i++)
        {
            string name = names[i];
            if (name.Length == 0) continue;
            if (Math.Abs(name.Length - root.Length) > limit) continue;
            int distance = Distance(root, name, limit);
            if (distance <= limit) scored.Add((distance, name));
        }
    }

    static string RootOfCandidate(string candidate)
    {
        int colon = LastTopLevelColon(candidate);
        string s = colon >= 0 ? candidate.Substring(colon + 1) : candidate;
        if (s.Length > 0 && s[0] == '[') return s;
        if (s.Length > 0 && s[0] == '!') s = s.Substring(1);
        int slash = TopLevelIndexOf(s, '/');
        if (slash > 0) s = s.Substring(0, slash);
        int bracket = s.IndexOf('[');
        if (bracket > 0) s = s.Substring(0, bracket);
        return s.Trim();
    }

    /// <summary>带提前终止的 Levenshtein 距离：差超过 <paramref name="limit"/> 时返回 limit+1。</summary>
    static int Distance(string a, string b, int limit)
    {
        int n = a.Length, m = b.Length;
        if (Math.Abs(n - m) > limit) return limit + 1;
        if (n == 0) return m;
        if (m == 0) return n;
        var prev = new int[m + 1];
        var cur = new int[m + 1];
        for (int j = 0; j <= m; j++) prev[j] = j;
        for (int i = 1; i <= n; i++)
        {
            cur[0] = i;
            int rowMin = cur[0];
            char ca = a[i - 1];
            for (int j = 1; j <= m; j++)
            {
                int cost = ca == b[j - 1] ? 0 : 1;
                int v = prev[j - 1] + cost;
                int del = prev[j] + 1;
                if (del < v) v = del;
                int ins = cur[j - 1] + 1;
                if (ins < v) v = ins;
                cur[j] = v;
                if (v < rowMin) rowMin = v;
            }
            if (rowMin > limit) return limit + 1;
            var tmp = prev; prev = cur; cur = tmp;
        }
        return prev[m];
    }

    // ------------------------------------------------------------------
    // CSS 声明解析
    // ------------------------------------------------------------------

    static List<TailwindDeclaration> ExtractDeclarations(string css)
    {
        var result = new List<TailwindDeclaration>();
        int segStart = 0;
        for (int i = 0; i < css.Length; i++)
        {
            char c = css[i];
            if (c == '{')
            {
                segStart = i + 1;
            }
            else if (c == ';' || c == '}')
            {
                ConsiderSegment(css.Substring(segStart, i - segStart), result);
                segStart = i + 1;
            }
        }
        ConsiderSegment(css.Substring(segStart), result);
        return result;
    }

    static void ConsiderSegment(string segment, List<TailwindDeclaration> result)
    {
        segment = segment.Trim();
        if (segment.Length == 0 || segment[0] == '@') return;
        int colon = TopLevelIndexOf(segment, ':');
        if (colon <= 0) return;
        string property = segment.Substring(0, colon).Trim();
        string value = segment.Substring(colon + 1).Trim();
        if (property.Length == 0 || value.Length == 0) return;
        for (int i = 0; i < property.Length; i++)
        {
            char c = property[i];
            if (!(c == '-' || c == '_' || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))) return;
        }
        result.Add(new TailwindDeclaration(property, value));
    }

    static bool IsColorProperty(string property)
        => property == "color" || property == "fill" || property == "stroke" || property.EndsWith("-color", StringComparison.Ordinal);

    // ------------------------------------------------------------------
    // 前缀与集合辅助
    // ------------------------------------------------------------------

    static int LastTopLevelColon(string s)
    {
        int depth = 0;
        int last = -1;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '[' || c == '(') depth++;
            else if (c == ']' || c == ')') { if (depth > 0) depth--; }
            else if (c == ':' && depth == 0) last = i;
        }
        return last;
    }

    static int TopLevelIndexOf(string s, char target)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '[' || c == '(') depth++;
            else if (c == ']' || c == ')') { if (depth > 0) depth--; }
            else if (c == target && depth == 0) return i;
        }
        return -1;
    }

    static bool StartsWithDigitOrEmpty(string s) => s.Length == 0 || (s[0] >= '0' && s[0] <= '9');

    static bool Contains(string[] values, string value)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i] == value) return true;
        }
        return false;
    }

    static bool Contains(List<string> values, string value)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] == value) return true;
        }
        return false;
    }

    static int IndexOf(List<string> values, string value)
    {
        for (int i = 0; i < values.Count; i++)
        {
            if (values[i] == value) return i;
        }
        return -1;
    }

    static List<string> SplitWhitespace(string s)
    {
        var result = new List<string>();
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i])) i++;
            if (i > start) result.Add(s.Substring(start, i - start));
        }
        return result;
    }

    static int Find(int[] parent, int i)
    {
        while (parent[i] != i)
        {
            parent[i] = parent[parent[i]];
            i = parent[i];
        }
        return i;
    }

    static void Union(int[] parent, int a, int b)
    {
        int ra = Find(parent, a);
        int rb = Find(parent, b);
        if (ra != rb) parent[rb] = ra;
    }

    void SortAndDedupe(List<TailwindCompletion> results)
    {
        if (results.Count < 2) return;
        results.Sort((a, b) =>
        {
            int c = a.Rank.CompareTo(b.Rank);
            return c != 0 ? c : string.CompareOrdinal(a.Text, b.Text);
        });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int write = 0;
        for (int read = 0; read < results.Count; read++)
        {
            if (!seen.Add(results[read].Text)) continue;
            results[write++] = results[read];
        }
        if (write < results.Count) results.RemoveRange(write, results.Count - write);
    }

    static List<string> NormalizeDistinct(IEnumerable<string>? classes)
    {
        var result = new List<string>();
        if (classes == null) return result;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in classes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string value = raw.Trim();
            if (seen.Add(value)) result.Add(value);
        }
        return result;
    }

    static List<string> NormalizeKeepDuplicates(IEnumerable<string>? classes)
    {
        var result = new List<string>();
        if (classes == null) return result;
        foreach (var raw in classes)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            result.Add(raw.Trim());
        }
        return result;
    }

    static readonly string[] s_compounds = { "group", "peer", "not", "has", "in" };

    static readonly string[] s_spacingScale =
    {
        "0", "0.5", "1", "1.5", "2", "2.5", "3", "3.5", "4", "5", "6", "7", "8", "9", "10", "11", "12",
        "14", "16", "20", "24", "28", "32", "36", "40", "44", "48", "52", "56", "60", "64", "72", "80", "96",
    };

    static readonly string[] s_intScale = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12" };

    static readonly string[] s_fractions = { "1/2", "1/3", "2/3", "1/4", "2/4", "3/4", "1/5", "2/5", "3/5", "4/5", "1/6", "5/6" };

    static readonly string[] s_opacity = { "0", "5", "10", "15", "20", "25", "30", "35", "40", "45", "50", "55", "60", "65", "70", "75", "80", "85", "90", "95", "100" };
}
