using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Selectors;

namespace AwAUI.UI;

public sealed partial class RenderPipeline
{
    // 只确认由本管线精确标脏的连续替换。外部直接改动引擎时，代号不匹配仍走全量路径。
    int? _targetedGeneration;
    /// <summary>待处理的定向失效中含规则替换（不只是视口变化）：有容器查询时仍需全量重算。</summary>
    bool _targetedRules;
    internal bool HasPendingRuleChange => _targetedGeneration.HasValue;
    RuleTargets? _ruleTargets;
    internal int RuleTargetScans => _ruleTargets?.Scans ?? 0;

    bool TryInvalidateRules(StyleSheet before, StyleSheet after, int previousGeneration, bool sameFeatures)
    {
        if (_root is null || _fullRestyle || (previousGeneration != _resolvedInputGeneration && previousGeneration != _targetedGeneration)
            || before.SourceName != after.SourceName || before.Diagnostics.Count != 0 || after.Diagnostics.Count != 0) return false;

        var index = _ruleTargets ??= new RuleTargets();
        if (!index.TryFind(_root.RootElement, before, after, sameFeatures)) return false;
        _targetedGeneration = _engine.InputGeneration;
        _targetedRules = true;
        // 一次合并请求；即使候选集为空，轮询 NeedsFrame 的宿主也要消费新的输入代号。
        foreach (var target in index.Targets) target.MarkDirtyQuiet(ElementDirtyFlags.Style);
        _root.RequestFrame();
        return true;
    }

    // 缓存必要条件而非上次的匹配结果，祖先、状态和兄弟关系仍由正常级联判定。
    // 只按需索引一组键，限制持有的节点和差分规模。高密度换肤保留批量绘制路径。
    sealed class RuleTargets
    {
        const int MaxTargets = 256, MaxKeys = 32;
        List<(byte Kind, string Value)> _keys = new(), _scratch = new();
        readonly Stack<Element> _parents = new();
        internal readonly List<Element> Targets = new();
        internal int Scans;
        bool _dense;

        internal void Forget()
        {
            _keys.Clear();
            Targets.Clear();
            _dense = false;
        }

        internal bool TryFind(Element root, StyleSheet a, StyleSheet b, bool sameFeatures)
        {
            _scratch.Clear();
            if (sameFeatures)
            {
                // 重绑已验证数量、顺序和选择器文本。仅提取变化规则的一份必要键。
                for (int i = 0; i < b.Rules.Count; i++)
                {
                    if (SameRule(a, i, b, i)) continue;
                    var rule = (CssStyleRule)b.Rules[i];
                    var selectors = rule.Selectors.Selectors;
                    if (selectors.Count == 1 && selectors[0] is { PseudoElement: null } selector
                        && selector.Subject.Selectors is { Count: > 0 } parts && parts[^1] is ClassSelector cls)
                    {
                        if (_scratch.Count == MaxKeys) return false;
                        _scratch.Add((1, cls.Name));
                    }
                    else if (!Collect(rule)) return false;
                }
            }
            else if (!CollectChanges(a, b)) return false;
            if (_scratch.Count == 0) { Forget(); return true; }
            if (SameKeys()) return !_dense;
            Forget();
            (_keys, _scratch) = (_scratch, _keys);
            Scans++;
            string? singleClass = _keys.Count == 1 && _keys[0].Kind == 1 ? _keys[0].Value : null;
            _parents.Push(root);
            while (_parents.Count != 0)
            {
                var e = _parents.Pop();
                if (!Add(e, singleClass)) return false;
                var children = e.Children;
                // 只要一个连续前缀已经超过上限，就不必为即将丢弃的候选分配 256 个槽位。
                if (singleClass is not null && children.Count > MaxTargets)
                {
                    int i = 0;
                    while (i <= MaxTargets && !children[i].IsTextNode && children[i].HasClass(singleClass)) i++;
                    if (i > MaxTargets) return Dense();
                }
                if (!ScanChildren(children, singleClass)) return false;
            }
            return true;
        }

        // 长循环独立于规则差分，避免首次扫描宽列表时同时优化整个 TryFind。
        bool ScanChildren(IReadOnlyList<Element> children, string? singleClass)
        {
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child.IsTextNode) continue;
                if (child.Children.Count != 0) _parents.Push(child);
                else if (!Add(child, singleClass)) return false;
            }
            return true;
        }

        bool Dense()
        {
            _parents.Clear();
            Targets.Clear();
            _dense = true;
            return false;
        }

        bool Add(Element e, string? singleClass)
        {
            if (singleClass is null ? !Matches(e) : !e.HasClass(singleClass)) return true;
            if (Targets.Count == MaxTargets) return Dense();
            Targets.Add(e);
            return true;
        }

        bool Matches(Element e)
        {
            foreach (var (kind, value) in _keys)
            {
                bool matches = kind switch
                {
                    0 => e.Id == value,
                    1 => e.HasClass(value),
                    2 => string.Equals(e.Tag, value, StringComparison.OrdinalIgnoreCase),
                    4 => e.Parent is null,
                    _ => true,
                };
                if (matches) return true;
            }
            return false;
        }

        bool SameKeys()
        {
            if (_keys.Count != _scratch.Count) return false;
            for (int i = 0; i < _keys.Count; i++)
                if (_keys[i] != _scratch[i]) return false;
            return true;
        }

        // 比较原始区间而不是哈希。增删跳过公共前后缀，等长时也跳过中间未变化的规则。
        bool CollectChanges(StyleSheet a, StyleSheet b)
        {
            int left = 0, endA = a.Rules.Count, endB = b.Rules.Count;
            while (left < endA && left < endB && SameRule(a, left, b, left)) left++;
            while (left < endA && left < endB && SameRule(a, endA - 1, b, endB - 1)) { endA--; endB--; }
            for (int i = left; i < Math.Max(endA, endB); i++)
            {
                if (endA == endB && SameRule(a, i, b, i)) continue;
                if (i < endA && !Collect(a.Rules[i])) return false;
                if (i < endB && !Collect(b.Rules[i])) return false;
            }
            return true;
        }

        static bool SameRule(StyleSheet a, int i, StyleSheet b, int j)
        {
            var x = a.Rules[i];
            var y = b.Rules[j];
            if (ReferenceEquals(x, y)) return true;
            if (x.GetType() != y.GetType() || x.Range.Length != y.Range.Length) return false;
            return a.Text.AsSpan(x.Range.Start.Offset, x.Range.Length).SequenceEqual(b.Text.AsSpan(y.Range.Start.Offset, y.Range.Length));
        }

        bool Collect(CssRule rule)
        {
            if (rule is not CssStyleRule { ChildRules.Count: 0 } style || style.Selectors.Selectors.Count == 0) return false;
            foreach (var selector in style.Selectors.Selectors)
            {
                if (selector.PseudoElement is not null) return false;
                var subject = selector.Subject;
                if (subject.Selectors.Count == 1 && subject.Selectors[0] is PseudoClassSelector { PseudoClass: PseudoClass.Root })
                    _scratch.Add((4, string.Empty));
                else if (subject.Selectors.Count > 1 && subject.Selectors[^1] is ClassSelector last)
                    _scratch.Add((1, last.Name)); // .row.hit 优先取末尾的限定类
                else if (!StyleInvalidation.TryCollectCompoundKeys(subject, _scratch, 0)) return false;
                if (_scratch.Count > MaxKeys) return false;
            }
            // 属性可能由控件反射而非 class/id 观察器更新，不能跨帧缓存其候选集。
            foreach (var key in _scratch) if (key.Kind == 3 || key.Value == "*") return false;
            return true;
        }
    }
}
