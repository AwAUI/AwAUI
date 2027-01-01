using System;
using AwAUI.Css.Selectors;

namespace AwAUI.Css.Syntax;

internal sealed partial class CssParser
{
    // 只在一次 ParseIncremental 内持有旧文本；新树不引用旧树的 Parent 或源文件。
    CssLayerBlockRule? _previousUtilities;
    string? _previousText;
    int _commonPrefix;
    int _previousIndex;

    internal void ReuseUtilities(CssLayerBlockRule layer, string previousText)
    {
        _previousUtilities = layer;
        _previousText = previousText;
        _commonPrefix = _src.Original.AsSpan().CommonPrefixLength(previousText.AsSpan());
    }

    // 仅在解析器已经到达顶层 utilities 块内的规则边界时调用。长度差只用来定位候选，
    // 不能证明规则未改变（一次更新可能插入多条规则、主题和动画），故仍逐字符确认。
    CssStyleRule? TryReuseUtility()
    {
        var previous = _previousUtilities!.Rules;
        string oldText = _previousText!;
        int start = _src.ToOriginalOffset(_tokenizer.Position);
        int oldStart = start < _commonPrefix ? start : start - _src.Original.Length + oldText.Length;
        while (_previousIndex < previous.Count && previous[_previousIndex].Range.Start.Offset < oldStart)
            _previousIndex++;
        if (_previousIndex == previous.Count || previous[_previousIndex] is not CssStyleRule
            { ParentStyleRule: null, ChildRules.Count: 0 } old || old.Range.Start.Offset != oldStart) return null;

        var range = old.Range;
        if (range.Length == 0 || range.Length > _src.Original.Length - start || oldText[range.End.Offset - 1] != '}'
            || !_src.Original.AsSpan(start, range.Length).SequenceEqual(oldText.AsSpan(oldStart, range.Length)))
            return null;

        // 即使整条规则没有位移，也要新建外壳：Finish 会把 Parent 设为新层，不能篡改旧快照。
        var position = _src.GetPosition(_tokenizer.Position);
        if (position == range.Start)
        {
            _tokenizer.Position = _src.FromOriginalOffset(range.End.Offset);
            return new CssStyleRule(null, old.SelectorText, old.Selectors, null, old.PreludeRange, range)
            {
                _declarations = old._declarations,
                CachedBlock = old.CachedBlock,
            };
        }

        // 后缀发生位移时，只有单个类选择器的复合项不含内层坐标。重建外层区间，
        // 声明仍从新文本读取，避免复用携带旧 SourceRange 的值、诊断或 DevTools 来源。
        if (old.Selectors.Count != 1 || old.Selectors[0] is not { Compounds.Count: 1, PseudoElement: null } complex
            || complex.Subject.SimpleItems is not [ClassSelector] || complex.Range != old.PreludeRange) return null;
        int mark = _tokenizer.Position;
        _tokenizer.Position = _src.FromOriginalOffset(start + old.PreludeRange.Length);
        var prelude = new SourceRange(position, _src.GetPosition(_tokenizer.Position));
        if (!_tokenizer.TryConsumeRuleBrace(out var brace))
        {
            _tokenizer.Position = mark;
            return null;
        }
        var selector = new ComplexSelector([complex.Subject], [], false, false, prelude);
        var rule = new CssStyleRule(null, old.SelectorText, new SelectorList(new[] { selector }), null, prelude,
            new SourceRange(position, brace.End));
        return ReadStyleBody(rule);
    }
}
