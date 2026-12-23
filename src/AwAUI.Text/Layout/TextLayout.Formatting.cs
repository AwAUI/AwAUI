using System;

namespace AwAUI.Text;

// 行级排版（TextFormatter / TextLine）：每一行是一个只含一行的 TextLayout 视图，与格式化器持有的整段布局共享整形结果。
// 断行（FindLineEnd）、行内重排与度量（FinishLine）、对齐（PositionLines）以及命中测试、光标、选区与绘制全部走段落布局的同一套代码。
public sealed partial class TextLayout
{
    /// <summary>
    /// 行视图的构造：共享 <paramref name="source"/> 的整形、分段与双向分析结果（构建后不再改写），只有行、行片段与绘制缓存是自己的。
    /// 不修改 <paramref name="source"/>。
    /// </summary>
    TextLayout(TextLayout source, float maxWidth)
    {
        _engine = source._engine;
        _style = source._style;
        _source = source._source;
        _sourceLength = source._sourceLength;
        _text = source._text;
        _shapeText = source._shapeText;
        _levels = source._levels;
        _singleParaLevel = source._singleParaLevel;
        _rich = source._rich;
        _styles = source._styles;
        _strutStyle = source._strutStyle;
        _strutAbove = source._strutAbove;
        _strutBelow = source._strutBelow;
        _strutXHeight = source._strutXHeight;
        _items = source._items;
        _pieces = source._pieces;
        _directGlyphs = source._directGlyphs;
        _units = source._units;
        _unitCount = source._unitCount;
        _unitOfChar = source._unitOfChar;
        _segments = source._segments;
        _segmentCount = source._segmentCount;
        _isShared = true;
        _laidOut = true;
        _maxWidth = maxWidth;
    }

    /// <summary>
    /// <paramref name="offset"/> 处能否开始一行；能时给出它对应的单元。可以开始一行的位置：字素簇边界且不在连字内部
    /// （断行机会处总是可以）；文本末尾只在空文本或以强制换行结束时有一个空行。
    /// </summary>
    internal int LineStartUnit(int offset)
    {
        if ((uint)offset > (uint)_sourceLength) throw new ArgumentOutOfRangeException("textPosition");
        if (offset == _sourceLength)
        {
            if (_unitCount != 0 && !IsHardBreakUnit(_unitCount - 1))
                throw new ArgumentOutOfRangeException("textPosition", "No line starts at the end of a text that does not end with a line break.");
            return _unitCount;
        }
        int u = UnitOfChar(offset);
        if (_units[u].Start != offset)
            throw new ArgumentException("The position is inside a grapheme cluster.", "textPosition");
        if (u > 0 && (_units[u - 1].Flags & UnitFlags.BreakAfter) == 0 && IsInsideGlyph(u))
            throw new ArgumentException("The position is inside a ligature; a line cannot start there.", "textPosition");
        return u;
    }

    /// <summary>从单元 <paramref name="start"/> 起按 <paramref name="maxWidth"/>（已规范化）排出一行，返回只含这一行的视图。</summary>
    internal TextLayout FormatLineView(int start, float maxWidth)
    {
        // 缩进只取决于行首位置：首行，以及 each-line 时强制换行之后的行
        bool first = start == 0 || (_style.IndentEachLine && IsHardBreakUnit(start - 1));
        float indent = first != _style.HangingIndent ? ResolveIndent(maxWidth) : 0;

        int end = start;
        if (start < _unitCount)
        {
            // 二分找到行首所在的断行段：FindLineEnd 从它向后扫描（从头扫描会使逐行排版长文本变成平方复杂度）
            int lo = 0, hi = _segmentCount - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (_segments[mid].UnitEnd <= start) lo = mid + 1;
                else hi = mid;
            }
            bool wrap = _style.Wraps && !float.IsPositiveInfinity(maxWidth);
            end = FindLineEnd(start, ref lo, maxWidth - indent, wrap, _style.OverflowWrap != OverflowWrap.Normal);
        }

        var view = new TextLayout(this, maxWidth);
        view._lines.Reset(1);
        view._frags.Reset(1);
        bool last = end == start || IsHardBreakUnit(end - 1) || end == _unitCount;
        view.FinishLine(0, start, end, last, forceEllipsis: false, maxWidth - indent);
        view._lines[0].Indent = indent;
        view.PositionLines(maxWidth);
        view._frags.TrimExcess();
        return view;
    }

    /// <summary>行视图的行之后是否没有任何行（含强制换行之后的末尾空行）。</summary>
    internal bool IsFinalLineView => _lines[0].UnitEnd >= _unitCount && (_lines[0].UnitStart == _unitCount || !_lines[0].HardBreak);

    internal bool IsLineRightToLeft => (_lines[0].ParaLevel & 1) != 0;
}
