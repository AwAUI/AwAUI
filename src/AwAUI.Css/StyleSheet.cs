using System;
using System.Collections.Generic;
using AwAUI.Css.Syntax;

namespace AwAUI.Css;

/// <summary>
/// 解析后的样式表：规则树 + 诊断。运行时样式表、DevTools 实时编辑与热重载都经由 <see cref="Parse"/>（design/08）。
/// </summary>
public sealed class StyleSheet
{
    StyleSheet(string text, string? sourceName, IReadOnlyList<CssRule> rules, IReadOnlyList<CssDiagnostic> diagnostics)
    {
        Text = text;
        SourceName = sourceName;
        Rules = rules;
        Diagnostics = diagnostics;
    }

    /// <summary>原始文本。</summary>
    public string Text { get; }

    /// <summary>来源名称（文件路径等），可为 null。</summary>
    public string? SourceName { get; }

    /// <summary>顶层规则。被错误恢复丢弃的规则不在其中。</summary>
    public IReadOnlyList<CssRule> Rules { get; }

    /// <summary>解析过程中产生的全部诊断，按出现顺序。</summary>
    public IReadOnlyList<CssDiagnostic> Diagnostics { get; }

    /// <summary>按 CSS Syntax 3「解析样式表」算法解析，永不抛出语法异常。</summary>
    public static StyleSheet Parse(string text, string? sourceName = null)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var diagnostics = new List<CssDiagnostic>();
        var source = new CssSourceText(text);
        var parser = new CssParser(source, diagnostics);
        var rules = parser.ParseStyleSheet();
        return new StyleSheet(text, sourceName, rules, diagnostics);
    }

    /// <summary>
    /// 增量解析：<paramref name="previous"/> 是修改前文本的解析结果，<paramref name="changedAt"/> 是第一个可能发生变化的
    /// 顶层规则起点（该点之前的内容必须逐字符相同）。前缀规则与诊断直接复用（它们的源码区间在新文本中仍然有效），
    /// 只从 <paramref name="changedAt"/> 开始重新解析；结果与整段 <see cref="Parse"/> 等价，但开销只与变化后的尾部有关。
    /// <para>
    /// 如果前缀并不相同、发生变化的位置落在某个顶层规则内部，或参数越界，则自动退回整段解析。
    /// 返回值是新对象；<paramref name="previous"/> 不被修改。
    /// </para>
    /// </summary>
    public static StyleSheet ParseIncremental(string text, string? sourceName, StyleSheet previous, int changedAt)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (previous is null) throw new ArgumentNullException(nameof(previous));
        if (changedAt < 0 || changedAt > text.Length) throw new ArgumentOutOfRangeException(nameof(changedAt));
        if (changedAt > previous.Text.Length
            || string.CompareOrdinal(previous.Text, 0, text, 0, changedAt) != 0)
            return Parse(text, sourceName);

        var rules = new List<CssRule>(previous.Rules.Count + 4);
        // 与解析器一致：只有 @import、@layer 语句与被忽略的未知 at 规则不禁止后续 @import。
        // 前缀里没有这样的规则（或根本没有规则）时，尾部仍可合法地以 @import 开头。
        bool importAllowed = true;
        int tokenizeFrom = 0;
        foreach (var rule in previous.Rules)
        {
            if (rule.Range.End.Offset <= changedAt)
            {
                rules.Add(rule);
                tokenizeFrom = rule.Range.End.Offset;
                if (rule is not CssImportRule
                    && rule is not CssLayerStatementRule
                    && rule is not CssUnknownAtRule { IsKnownUnsupported: false })
                    importAllowed = false;
                continue;
            }
            // 变化落在一条顶层规则内部：无法从规则中间继续，退回整段解析
            if (rule.Range.Start.Offset < changedAt) return Parse(text, sourceName);
            // 变化正好落在下一条顶层规则起点：该位置在旧文本中已位于规则边界，绝不处于注释或记号内部，可直接从此处分词
            if (rule.Range.Start.Offset == changedAt) tokenizeFrom = changedAt;
            break;
        }

        var diagnostics = new List<CssDiagnostic>();
        foreach (var d in previous.Diagnostics)
        {
            if (d.Range.End.Offset <= changedAt) diagnostics.Add(d);
            // 跨过变化点的诊断属于被丢弃的规则（错误恢复）：尾部解析可能不再报告它，退回整段解析
            else if (d.Range.Start.Offset < changedAt) return Parse(text, sourceName);
        }

        var parser = new CssParser(new CssSourceText(text), diagnostics, tokenizeFrom, changedAt);
        // Tailwind 的外部变化通知仍是顶层边界；只在无诊断的旧树上额外复用层内规则。
        // 恢复过的坏规则可能没有对应节点，不能据此跳过分词或诊断。
        if (previous.Diagnostics.Count == 0 && rules.Count < previous.Rules.Count
            && previous.Rules[rules.Count] is CssLayerBlockRule { Name: "utilities" } layer
            && layer.Range.Start.Offset == changedAt)
            parser.ReuseUtilities(layer, previous.Text);
        rules.AddRange(parser.ParseStyleSheet(changedAt, importAllowed));
        return new StyleSheet(text, sourceName, rules, diagnostics);
    }

    /// <summary>
    /// 解析声明列表（内联样式 <c>Style = "padding: 8px"</c>、DevTools 的 setStyleText）。其中的规则被丢弃并报告。
    /// </summary>
    public static IReadOnlyList<CssDeclaration> ParseDeclarations(string text, List<CssDiagnostic>? diagnostics = null)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var parser = new CssParser(new CssSourceText(text), diagnostics ?? new List<CssDiagnostic>());
        return parser.ParseDeclarationList();
    }

    // 规则树不可变。后台预解析和首次注册都可以发布完成标志，后续注册直接使用规则上的声明块。
    // 有值层诊断的块只属于各自的注册句柄，不能标记为整表可复用。
    internal volatile bool DeclarationBlocksReady;

    /// <summary>
    /// 预先将本样式表全部无诊断规则的声明值解析并缓存到规则自身的 <c>CachedBlock</c>（可在启动期后台线程执行，
    /// 使主线程 <c>StyleEngine.AddStyleSheet</c> 跳过数百条规则的值解析与词法扫描）。
    /// </summary>
    public void PreparseDeclarations()
    {
        if (DeclarationBlocksReady) return;
        bool complete = true;
        var diagnostics = new List<CssDiagnostic>();
        foreach (var rule in EnumerateRules())
        {
            if (rule is CssStyleRule s)
            {
                if (s.CachedBlock is not null) continue;
                var decls = s.Declarations;
                if (decls.Count == 0) continue;
                diagnostics.Clear();
                var block = Values.PropertyDeclarationBlock.ParseCore(decls, diagnostics, releaseParsedTokens: true);
                if (diagnostics.Count == 0) s.CachedBlock = block;
                else complete = false;
            }
            else if (rule is CssNestedDeclarationsRule n)
            {
                if (n.CachedBlock is not null) continue;
                var decls = n.Declarations;
                if (decls.Count == 0) continue;
                diagnostics.Clear();
                var block = Values.PropertyDeclarationBlock.ParseCore(decls, diagnostics, releaseParsedTokens: true);
                if (diagnostics.Count == 0) n.CachedBlock = block;
                else complete = false;
            }
        }
        if (complete) DeclarationBlocksReady = true;
    }

    /// <summary>先序遍历全部规则（含嵌套规则、分组规则内的规则与关键帧）。</summary>
    public IEnumerable<CssRule> EnumerateRules()
    {
        var stack = new Stack<(IReadOnlyList<CssRule> list, int index)>();
        stack.Push((Rules, 0));
        while (stack.Count > 0)
        {
            var (list, index) = stack.Pop();
            if (index >= list.Count) continue;
            stack.Push((list, index + 1));
            var rule = list[index];
            yield return rule;
            if (rule.ChildRules.Count > 0) stack.Push((rule.ChildRules, 0));
        }
    }

    /// <summary>
    /// 用于跨多张 Tailwind 应用样式表去重 <c>@layer base</c> 与 <c>@layer utilities</c> 中的无条件重复规则：
    /// 后加载的应用样式表若再次发出与库样式表完全相同的基线工具（如 <c>.hidden</c>、<c>.text-center</c>、<c>.p-6</c>）
    /// 或 Preflight 规则，会把先加载样式表中的响应式 / 变体规则（如 <c>.sm\:block</c>、<c>.md\:p-12</c>）与主题基线覆盖掉。
    /// </summary>
    internal readonly struct LayeredRuleSignature : IEquatable<LayeredRuleSignature>
    {
        // 两种可去重层只需一个标志。引用不可变叶子，避免常驻索引再保存三份引用。
        readonly CssStyleRule _rule;
        readonly bool _utilities;
        readonly int _hashCode;

        public LayeredRuleSignature(bool utilities, CssStyleRule rule)
        {
            _rule = rule;
            _utilities = utilities;
            unchecked
            {
                int hash = utilities ? 17 : 19;
                hash = hash * 31 + StringComparer.Ordinal.GetHashCode(rule.SelectorText);
                for (int i = 0; i < _rule.Declarations.Count; i++)
                {
                    var d = _rule.Declarations[i];
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(d.Name);
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(d.ValueText);
                    hash = hash * 31 + (d.Important ? 1 : 0);
                }
                _hashCode = hash;
            }
        }

        public bool Equals(LayeredRuleSignature other)
        {
            if (_hashCode != other._hashCode
                || _utilities != other._utilities
                || !string.Equals(_rule.SelectorText, other._rule.SelectorText, StringComparison.Ordinal)
                || _rule.Declarations.Count != other._rule.Declarations.Count)
                return false;
            for (int i = 0; i < _rule.Declarations.Count; i++)
            {
                var a = _rule.Declarations[i];
                var b = other._rule.Declarations[i];
                if (a.Important != b.Important
                    || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                    || !string.Equals(a.ValueText, b.ValueText, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) => obj is LayeredRuleSignature other && Equals(other);

        public override int GetHashCode() => _hashCode;
    }

    /// <summary>收集本样式表顶层 <c>@layer base</c> / <c>@layer utilities</c> 中可去重的无条件叶子规则签名。</summary>
    internal static void CollectUnconditionalLayeredRules(StyleSheet sheet, HashSet<LayeredRuleSignature> seen)
    {
        for (int i = 0; i < sheet.Rules.Count; i++)
        {
            if (sheet.Rules[i] is not CssLayerBlockRule layer) continue;
            if (!IsDeduplicableTailwindLayer(layer.Name, out bool utilities)) continue;
            for (int j = 0; j < layer.Rules.Count; j++)
            {
                if (layer.Rules[j] is CssStyleRule { ChildRules.Count: 0 } styleRule
                    && (!utilities || !IsVariantUtilitySelector(styleRule.SelectorText)))
                {
                    seen.Add(new LayeredRuleSignature(utilities, styleRule));
                }
            }
        }
    }

    /// <summary>
    /// 返回过滤掉 <paramref name="seen"/> 中已出现过的无条件 <c>@layer base</c> / <c>@layer utilities</c> 叶子规则的新样式表；
    /// 若无需过滤则原样返回 <paramref name="sheet"/>。保留的规则直接复用原实例与其 <c>CachedBlock</c>。
    /// </summary>
    internal static StyleSheet DeduplicateUnconditionalLayeredRules(StyleSheet sheet, HashSet<LayeredRuleSignature> seen)
    {
        if (seen.Count == 0) return sheet;
        List<CssRule>? filteredTop = null;
        for (int i = 0; i < sheet.Rules.Count; i++)
        {
            var topRule = sheet.Rules[i];
            if (topRule is CssLayerBlockRule layer && IsDeduplicableTailwindLayer(layer.Name, out bool utilities))
            {
                List<CssRule>? filteredChildren = null;
                for (int j = 0; j < layer.Rules.Count; j++)
                {
                    var child = layer.Rules[j];
                    bool duplicate = child is CssStyleRule { ChildRules.Count: 0 } styleRule
                        && (!utilities || !IsVariantUtilitySelector(styleRule.SelectorText))
                        && seen.Contains(new LayeredRuleSignature(utilities, styleRule));
                    if (duplicate)
                    {
                        if (filteredChildren is null)
                        {
                            filteredChildren = new List<CssRule>(layer.Rules.Count - 1);
                            for (int k = 0; k < j; k++) filteredChildren.Add(layer.Rules[k]);
                        }
                    }
                    else
                    {
                        filteredChildren?.Add(child);
                    }
                }
                if (filteredChildren is not null)
                {
                    if (filteredTop is null)
                    {
                        filteredTop = new List<CssRule>(sheet.Rules.Count);
                        for (int k = 0; k < i; k++) filteredTop.Add(sheet.Rules[k]);
                    }
                    if (filteredChildren.Count > 0)
                        filteredTop.Add(new CssLayerBlockRule(layer.Name, filteredChildren, layer.Range));
                    continue;
                }
            }
            filteredTop?.Add(topRule);
        }
        if (filteredTop is null) return sheet;
        var result = new StyleSheet(sheet.Text, sheet.SourceName, filteredTop, sheet.Diagnostics);
        result.DeclarationBlocksReady = sheet.DeclarationBlocksReady;
        return result;
    }

    static bool IsDeduplicableTailwindLayer(string? name, out bool utilities)
    {
        if (string.Equals(name, "utilities", StringComparison.Ordinal))
        {
            utilities = true;
            return true;
        }
        utilities = false;
        return string.Equals(name, "base", StringComparison.Ordinal);
    }

    /// <summary>
    /// 识别包含变体前缀（如 <c>.dark\:</c>、<c>.rtl\:</c>、<c>.data-\[...\]\:</c>）的工具选择器：
    /// 变体规则不跨表去重，确保后加载样式表新增基础工具与变体组合时变体仍排在其后。
    /// </summary>
    static bool IsVariantUtilitySelector(string selector)
    {
        int bracketDepth = 0;
        for (int i = 0; i < selector.Length - 1; i++)
        {
            if (selector[i] == '\\')
            {
                char escaped = selector[i + 1];
                if (escaped == '[') bracketDepth++;
                else if (escaped == ']' && bracketDepth > 0) bracketDepth--;
                else if (escaped == ':' && bracketDepth == 0) return true;
                i++;
            }
        }
        return false;
    }
}
