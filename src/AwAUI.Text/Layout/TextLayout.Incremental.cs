using System;
using System.ComponentModel;

namespace AwAUI.Text;

public sealed partial class TextLayout
{
    // Keep the overlap small even for an unbreakable word or a very wide viewport.
    const int MaxTailLength = 2048;

    /// <summary>
    /// Updates an exclusively owned plain paragraph at its current width. The caller must
    /// keep style, fonts and shaping environment unchanged. On success rows above dirtyTop
    /// are unchanged; on rejection the original layout is untouched.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool TryUpdateTextTail(string text, out float dirtyTop)
    {
        dirtyTop = 0;
        if (!_laidOut || _lines.Count < 4 || !float.IsFinite(_maxWidth) || _maxWidth <= 0
            || _isShared || _directGlyphsShared || _source is null || !PlainTailLayout()
            || string.IsNullOrEmpty(text) || Math.Abs(text.Length - _sourceLength) > MaxTailLength)
            return false;

        int same = SourceSpan.CommonPrefixLength(text.AsSpan());
        if (same == 0 || same == text.Length && same == _sourceLength
            || Math.Max(text.Length, _sourceLength) - same > MaxTailLength) return false;
        int changed = _lines.Count - 1;
        while (changed > 0 && _lines[changed].StartOffset > same) changed--;
        if (changed < 3) return false;

        // The changed word may move back onto the previous line. Start another line
        // earlier so the shaper and line breaker have unchanged context at the join.
        int first = changed - 1;
        int offset = _lines[first - 1].StartOffset;
        int join = _lines[first].StartOffset;
        if (offset <= 0 || join >= text.Length || Math.Max(text.Length, _sourceLength) - offset > MaxTailLength
            || !IsSimpleTail(text.AsSpan(offset)) || !IsSimpleTail(SourceSpan[offset..])) return false;

        var tail = new TextLayout(_engine, _style, text.Substring(offset), Array.Empty<StyleSpan>(), Array.Empty<PlaceholderRun>());
        if (!tail.PlainTailLayout() || (_directGlyphs is null) != (tail._directGlyphs is null)
            || !ReferenceEquals(_styles[0].Primary, tail._styles[0].Primary)) return false;
        tail.Layout(_maxWidth);
        int skip = join - offset;
        if (tail._lines.Count < 2 || tail._lines[1].StartOffset != skip
            || (_units[join - 1].Flags & UnitFlags.BreakAfter) == 0) return false;

        // Never join in a grapheme, shaped word or emergency-wrapped segment. Check
        // the overlap, including kerning at the final boundary, before writing anything.
        for (int i = 0; i < skip; i++)
        {
            ref var a = ref _units[offset + i];
            ref var b = ref tail._units[i];
            if (a.Flags != b.Flags || a.Advance != b.Advance || a.GlyphCount != b.GlyphCount) return false;
        }
        int oldPiece = _units[join].Piece;
        int newPiece = tail._units[skip].Piece;
        int oldItem = _pieces[_units[join - 1].Piece].Item;
        int newItem = tail._pieces[tail._units[skip - 1].Piece].Item;
        bool splitOldPiece = false;
        if (_directGlyphs is null)
        {
            if (_pieces[oldPiece].Start != join)
            {
                if (!CanSplitChunkPiece(this, oldPiece, join)) return false;
                splitOldPiece = true;
            }
            if (tail._pieces[newPiece].Start != skip && !CanSplitChunkPiece(tail, newPiece, skip))
                return false;
        }
        if (_items[oldItem].Script != tail._items[newItem].Script
            || !ReferenceEquals(_items[oldItem].Face, tail._items[newItem].Face)) return false;
        int oldSegment = _segmentCount - 1;
        while (oldSegment > 0 && _segments[oldSegment].UnitStart > join) oldSegment--;
        int newSegment = 0;
        while (newSegment < tail._segmentCount && tail._segments[newSegment].UnitStart < skip) newSegment++;
        if (_segments[oldSegment].UnitStart != join || newSegment == tail._segmentCount
            || tail._segments[newSegment].UnitStart != skip) return false;

        dirtyTop = _lines[first].Top;
        int itemDelta = oldItem - newItem;
        int dstPieceBase = splitOldPiece ? oldPiece + 1 : oldPiece;
        int pieceDelta = dstPieceBase - newPiece;
        int itemStart = _items[oldItem].Start;
        int itemCount = tail._items.Length + itemDelta;
        int oldCount = _pieces[_units[_unitCount - 1].Piece].Item + 1;
        // The single-item fast path uses Length == 1 as an invariant.
        if (itemCount == 1 && _items.Length != 1) _items = new Item[1];
        else
        {
            Grow(ref _items, itemCount);
            if (oldCount > itemCount) Array.Clear(_items, itemCount, oldCount - itemCount);
        }
        for (int i = newItem; i < tail._items.Length; i++)
        {
            var item = tail._items[i];
            item.Start = i == newItem ? itemStart : item.Start + offset;
            item.End += offset;
            _items[i + itemDelta] = item;
        }
        if (_directGlyphs is not null)
        {
            Grow(ref _directGlyphs, text.Length);
            tail._directGlyphs!.AsSpan(skip, text.Length - join).CopyTo(_directGlyphs.AsSpan(join));
        }
        else
        {
            if (splitOldPiece) _pieces[oldPiece].End = join;
            int previousEnd = _units[_unitCount - 1].Piece + 1;
            int end = tail._pieces.Length + pieceDelta;
            Grow(ref _pieces, end);
            if (end < previousEnd) Array.Clear(_pieces, end, previousEnd - end);
            for (int i = newPiece; i < tail._pieces.Length; i++)
            {
                var piece = tail._pieces[i];
                piece.Start = i == newPiece && piece.Start < skip ? join : piece.Start + offset;
                piece.End += offset;
                piece.Item += itemDelta;
                _pieces[i + pieceDelta] = piece;
            }
        }
        Grow(ref _units, text.Length);
        for (int i = skip; i < tail._unitCount; i++)
        {
            var unit = tail._units[i];
            unit.Start += offset;
            unit.End += offset;
            unit.Piece += pieceDelta;
            if (_directGlyphs is not null) unit.GlyphStart += offset;
            _units[i + offset] = unit;
        }
        _unitCount = text.Length;
        _segmentCount = oldSegment + tail._segmentCount - newSegment;
        Grow(ref _segments, _segmentCount);
        for (int i = newSegment; i < tail._segmentCount; i++)
        {
            var segment = tail._segments[i];
            segment.UnitStart += offset;
            segment.UnitEnd += offset;
            segment.HangStart += offset;
            _segments[oldSegment++] = segment;
        }
        _source = text;
        _sourceLength = text.Length;
        _text = _shapeText = text;
        _minIntrinsic = _maxIntrinsic = float.NaN;
        _layoutExtras = null;
        _reusableFastPaintData = null;
        ReplaceTailLines(tail, first, offset, itemDelta);
        ReplaceTailPaint(first, join);
        return true;
    }

    bool PlainTailLayout() => _rich is null && _levels is null && _unitOfChar is null
        && _singleParaLevel == 0 && _styles.Length == 1 && _unitCount == _sourceLength
        && ReferenceEquals(_styles[0].Style, _style.TextStyle)
        && ReferenceEquals(_source, _text) && ReferenceEquals(_text, _shapeText)
        && _style.WhiteSpace == WhiteSpace.Normal && _style.WordBreak == WordBreak.Normal
        && _style.OverflowWrap == OverflowWrap.Normal && _style.TextWrapStyle != TextWrapStyle.Balance
        && _style.TextAlign is TextAlign.Start or TextAlign.Left
        && _style.TextIndent == 0 && _style.TextIndentPercent == 0 && _style.MaxLines <= 0
        && string.IsNullOrEmpty(_style.Ellipsis) && _style.TextStyle.TextTransform == TextTransform.None
        && _style.TextStyle.Decoration == 0 && _style.TextStyle.Shadows is not { Count: > 0 };

    static bool CanSplitChunkPiece(TextLayout layout, int pieceIdx, int unitIdx)
    {
        if (unitIdx <= 0 || layout._units[unitIdx - 1].Piece != pieceIdx) return false;
        var script = layout._items[layout._pieces[pieceIdx].Item].Script;
        if (script is not (AwAUI.Unicode.Script.Han or AwAUI.Unicode.Script.Hiragana or AwAUI.Unicode.Script.Katakana or AwAUI.Unicode.Script.Hangul))
            return false;
        ref readonly var prev = ref layout._units[unitIdx - 1];
        ref readonly var cur = ref layout._units[unitIdx];
        return prev.GlyphCount > 0 && cur.GlyphCount > 0 && cur.GlyphStart >= prev.GlyphStart + prev.GlyphCount;
    }

    static bool IsSimpleTail(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
            if (c is not (>= ' ' and <= '~' or >= '\u4e00' and <= '\u9fff' or >= '\u3000' and <= '\u303f' or >= '\uff01' and <= '\uff60')) return false;
        return true;
    }

    static void Grow<T>(ref T[] data, int needed)
    {
        if (data.Length < needed) Array.Resize(ref data, Math.Max(needed, data.Length + data.Length / 2));
    }

    void ReplaceTailLines(TextLayout tail, int first, int offset, int itemDelta)
    {
        float y = _lines[first].Top;
        _frags.Truncate(_lines[first].FragStart);
        _lines.Truncate(first);
        _width = 0;
        for (int i = 0; i < first; i++) _width = Math.Max(_width, _lines[i].Width);
        for (int i = 1; i < tail._lines.Count; i++)
        {
            var line = tail._lines[i];
            int from = line.FragStart;
            line.FragStart = _frags.Count;
            for (int j = from; j < from + line.FragCount; j++)
            {
                var frag = tail._frags[j];
                frag.UnitStart += offset;
                frag.UnitEnd += offset;
                frag.Item += itemDelta;
                _frags.Add(frag);
            }
            line.UnitStart += offset;
            line.UnitEnd += offset;
            line.ContentEnd += offset;
            line.HangStart += offset;
            line.LastContentUnit += offset;
            line.StartOffset += offset;
            line.EndOffset += offset;
            line.EndNoBreak += offset;
            line.Top = y;
            line.Baseline = y + line.Above;
            y += line.Height;
            _width = Math.Max(_width, line.Width);
            _lines.Add(line);
        }
        _height = y;
    }

    void ReplaceTailPaint(int first, int join)
    {
        var previous = _paintData;
        _paintData = null;
        if (previous is null) return;
        int oldCount = previous.ActiveRuns.Length;
        int keep = oldCount;
        while (keep > 0 && previous.Runs[keep - 1].UnitStart >= join) keep--;
        if (keep == 0 || previous.Runs[keep - 1].UnitEnd <= 0 || previous.Runs[keep - 1].UnitEnd > join) return;
        var tail = BuildPaintData(null, first);
        int count = keep + tail.Runs.Length;
        Grow(ref previous.Runs, count);
        if (count < oldCount) Array.Clear(previous.Runs, count, oldCount - count);
        previous.RunCount = count;
        tail.Runs.CopyTo(previous.Runs, keep);
        _paintData = previous;
    }
}
