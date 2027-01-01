using System;
using AwAUI.Css.Selectors;

namespace AwAUI.Css.Cascade;

public sealed partial class StyleEngine
{
    // 仅一张表的一段简单类发生增删。下一次编译仍按 CSS 顺序计算层、条件门、
    // @property、动画和全局顺序，只复用选择器的匹配索引及其 CompiledRule 槽位。
    sealed class UtilityIndexEdit(int first, int removed, int added)
    {
        public readonly int First = first;
        public readonly int Removed = removed;
        public readonly int End = first + added;
        public int Cursor;
    }

    UtilityIndexEdit? _utilityEdit;

    UtilityIndexEdit? PlanUtilityEdit(CascadeStyleSheet previous, CascadeStyleSheet next)
    {
        var a = previous.Sheet;
        var b = next.Sheet;
        if (_dirty || _batchDepth != 0 || previous.Origin != CascadeOrigin.Author
            || a.SourceName is null || !a.SourceName.StartsWith("tailwind:", StringComparison.Ordinal)
            || a.SourceName != b.SourceName || a.Rules.Count != b.Rules.Count
            || a.Diagnostics.Count != 0 || b.Diagnostics.Count != 0
            || previous.Diagnostics.Count != 0 || next.Diagnostics.Count != 0) return null;

        // 比较实际参与级联的规则，而不是只比较整张表的文本。跨表去重可能剔除
        // base / utilities 中的子规则，却保留原始文本和层的范围。
        CssLayerBlockRule? oldLayer = null, newLayer = null;
        for (int i = 0; i < a.Rules.Count; i++)
        {
            var x = a.Rules[i];
            var y = b.Rules[i];
            if (x is CssLayerBlockRule { Name: "utilities" } left)
            {
                if (oldLayer != null || y is not CssLayerBlockRule { Name: "utilities" } right) return null;
                oldLayer = left;
                newLayer = right;
                continue;
            }
            if (ReferenceEquals(x, y)) continue;
            if (!SameRule(a, x, b, y)) return null;
            if (x is CssLayerBlockRule { Name: "base" })
            {
                if (x.ChildRules.Count != y.ChildRules.Count) return null;
                for (int j = 0; j < x.ChildRules.Count; j++)
                    if (!SameRule(a, x.ChildRules[j], b, y.ChildRules[j])) return null;
            }
        }
        if (oldLayer == null || newLayer == null) return null;
        var old = oldLayer.Rules;
        var current = newLayer.Rules;
        int start = 0, end = old.Count, nextEnd = current.Count;
        while (start < end && start < nextEnd && SameRule(a, old[start], b, current[start])) start++;
        while (end > start && nextEnd > start && SameRule(a, old[end - 1], b, current[nextEnd - 1]))
        {
            end--;
            nextEnd--;
        }
        // 大批次直接重建，避免逐个插槽移动后缀。复杂选择器、伪元素、嵌套、
        // 空声明或条件结构变化一律走完整路径，不能改变 :has / 样式共享的元数据。
        if (end - start > 32 || nextEnd - start > 32) return null;
        for (int i = start; i < nextEnd; i++)
            if (!IsUtilityLeaf(next, current[i])) return null;

        int offset = start < old.Count ? old[start].Range.Start.Offset : oldLayer.Range.End.Offset;
        int first = previous.CompiledStart;
        while (first < _compiledRules.Count && _compiledRules[first].Sheet == previous
            && _compiledRules[first].Source.Range.Start.Offset < offset) first++;
        for (int i = start; i < end; i++)
        {
            int index = first + (i - start);
            if (!IsUtilityLeaf(previous, old[i]) || index >= _compiledRules.Count
                || _compiledRules[index].Sheet != previous || _compiledRules[index].Source != old[i]) return null;
        }
        return new UtilityIndexEdit(first, end - start, nextEnd - start);
    }

    static bool SameRule(StyleSheet a, CssRule x, StyleSheet b, CssRule y) =>
        ReferenceEquals(x, y) || (x.GetType() == y.GetType() && x.Range.Length == y.Range.Length
            && a.Text.AsSpan(x.Range.Start.Offset, x.Range.Length).SequenceEqual(b.Text.AsSpan(y.Range.Start.Offset, y.Range.Length)));

    static bool IsUtilityLeaf(CascadeStyleSheet sheet, CssRule rule) =>
        rule is CssStyleRule { ParentStyleRule: null, ChildRules.Count: 0, Selectors.Count: 1 } style
        && style.Selectors[0] is { Compounds.Count: 1, PseudoElement: null, Subject.SimpleItems: [ClassSelector] }
        && sheet.TryGetBlock(rule, out var block) && !block.IsEmpty;
}
