using System;
using System.Globalization;
using AwAUI.Platform;

namespace AwAUI.Mobile;

/// <summary>
/// Android / iOS 输入法桥共用的纯文本编辑逻辑。所有范围都是 <see cref="ITextInputClient"/> 文档中的 UTF-16 下标；
/// 字素边界用 <see cref="StringInfo"/> 的 extended grapheme cluster，避免删除或移动时拆开代理对、组合序列与 emoji 序列。
/// </summary>
internal static class MobileTextInputEditing
{
    public static int ClampOffset(int offset, int length) =>
        Math.Min(Math.Max(0, offset), Math.Max(0, length));

    public static TextInputRange ClampRange(TextInputRange range, int length) => range.Clamp(Math.Max(0, length));

    /// <summary>返回 <paramref name="index"/> 之后最近的字素边界；越界时取文档端点。</summary>
    public static int NextGraphemeBoundary(string text, int index)
    {
        text ??= string.Empty;
        if (index >= text.Length) return text.Length;
        if (index < 0) return 0;
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            int start = e.ElementIndex;
            int end = start + e.GetTextElement().Length;
            if (index < end) return end;
        }
        return text.Length;
    }

    /// <summary>返回 <paramref name="index"/> 之前最近的字素边界；越界时取文档端点。</summary>
    public static int PreviousGraphemeBoundary(string text, int index)
    {
        text ??= string.Empty;
        if (index <= 0) return 0;
        if (index > text.Length) return text.Length;
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            int start = e.ElementIndex;
            int end = start + e.GetTextElement().Length;
            if (index <= end) return start;
        }
        return text.Length;
    }

    /// <summary>
    /// 按可见字符（字素簇）移动 <paramref name="offset"/> 步。无法完整移动到文档内位置时返回 null；
    /// 这对应 iOS <c>positionFromPosition:offset:</c> 失败时返回 nil 的约定。
    /// </summary>
    public static int? MoveByGraphemes(string text, int position, int offset)
    {
        int length = text?.Length ?? 0;
        if (position < 0 || position > length) return null;
        int result = position;
        if (offset > 0)
        {
            for (int i = 0; i < offset; i++)
            {
                if (result >= length) return null;
                result = NextGraphemeBoundary(text ?? string.Empty, result);
            }
        }
        else
        {
            for (int i = 0; i < -offset; i++)
            {
                if (result <= 0) return null;
                result = PreviousGraphemeBoundary(text ?? string.Empty, result);
            }
        }
        return result;
    }

    /// <summary>
    /// 带方向的移动。平台桥没有行布局，Up/Down 退化为与 Left/Right 相同的存储方向移动；
    /// 到达文档端点时返回端点（UIKit direction 重载的通常行为）。
    /// </summary>
    public static int MoveInDirection(string text, int position, bool forward, int offset)
    {
        int signed = forward ? Math.Max(0, offset) : -Math.Max(0, offset);
        return MoveByGraphemes(text, position, signed) ?? (forward ? (text?.Length ?? 0) : 0);
    }

    /// <summary>退格删除范围：优先删除选区；插入点处删除前一个完整字素簇。</summary>
    public static TextInputRange DeleteBackwardRange(string text, TextInputRange selection)
    {
        int length = text?.Length ?? 0;
        var sel = selection.Clamp(length);
        if (!sel.IsEmpty) return sel;
        int start = PreviousGraphemeBoundary(text ?? string.Empty, sel.Start);
        return new TextInputRange(start, sel.Start);
    }

    /// <summary>包含 <paramref name="offset"/> 的字素簇范围；末尾插入点取最后一个字素，空文档返回零长范围。</summary>
    public static TextInputRange GraphemeRangeAt(string text, int offset)
    {
        text ??= string.Empty;
        if (text.Length == 0) return new TextInputRange(0, 0);
        int index = ClampOffset(offset, text.Length - 1);
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            int start = e.ElementIndex;
            int end = start + e.GetTextElement().Length;
            if (index >= start && index < end) return new TextInputRange(start, end);
        }
        return new TextInputRange(text.Length, text.Length);
    }

    /// <summary>
    /// Android <c>commitText/setComposingText</c> 的 newCursorPosition 换算为插入文本内的相对偏移。
    /// 正值以文本末尾减一为基准（1 是常见的“文本之后”），非正值以文本起点为基准；结果限制在插入文本内。
    /// </summary>
    public static int AndroidCursorOffsetInInsertedText(int textLength, int newCursorPosition)
    {
        int length = Math.Max(0, textLength);
        long raw = newCursorPosition > 0 ? (long)length + newCursorPosition - 1 : newCursorPosition;
        return (int)Math.Min(length, Math.Max(0, raw));
    }

    /// <summary>光标前上下文（start of selection 之前，长度是 UTF-16 码元数）。</summary>
    public static string GetTextBeforeCursor(ITextInputClient client, int length)
    {
        var sel = client.Selection.Clamp(client.Length);
        int count = Math.Max(0, length);
        int start = Math.Max(0, sel.Start - count);
        return client.GetText(new TextInputRange(start, sel.Start));
    }

    /// <summary>光标后上下文（end of selection 之后，长度是 UTF-16 码元数）。</summary>
    public static string GetTextAfterCursor(ITextInputClient client, int length)
    {
        var sel = client.Selection.Clamp(client.Length);
        int end = Math.Min(client.Length, sel.End + Math.Max(0, length));
        return client.GetText(new TextInputRange(sel.End, end));
    }

    public static string GetSelectedText(ITextInputClient client) =>
        client.GetText(client.Selection.Clamp(client.Length));

    /// <summary>Android <c>getSurroundingText</c> 需要的连续上下文快照。</summary>
    public static MobileSurroundingText GetSurroundingText(ITextInputClient client, int beforeLength, int afterLength)
    {
        var sel = client.Selection.Clamp(client.Length);
        int start = Math.Max(0, sel.Start - Math.Max(0, beforeLength));
        int end = Math.Min(client.Length, sel.End + Math.Max(0, afterLength));
        string text = client.GetText(new TextInputRange(start, end));
        return new MobileSurroundingText(text, sel.Start - start, sel.End - start, start);
    }

    /// <summary>
    /// Android <c>deleteSurroundingText</c>：before/after 分别以 selection start/end 为界；
    /// 有组合时组合范围参与定位（与 AOSP BaseInputConnection 一致），但选区 / 组合本身不被删除。
    /// </summary>
    public static void DeleteSurroundingText(ITextInputClient client, int beforeLength, int afterLength)
    {
        var sel = client.Selection.Clamp(client.Length);
        int anchorStart = sel.Start;
        int anchorEnd = sel.End;
        if (client.Composition is { } composition)
        {
            var comp = composition.Clamp(client.Length);
            anchorStart = Math.Min(anchorStart, comp.Start);
            anchorEnd = Math.Max(anchorEnd, comp.End);
        }

        int deletedBefore = 0;
        if (beforeLength > 0)
        {
            int start = Math.Max(0, anchorStart - beforeLength);
            deletedBefore = anchorStart - start;
            if (deletedBefore > 0)
                client.ReplaceRange(new TextInputRange(start, anchorStart), string.Empty);
        }

        if (afterLength > 0)
        {
            int adjustedEnd = anchorEnd - deletedBefore;
            int end = Math.Min(client.Length, adjustedEnd + afterLength);
            if (end > adjustedEnd)
                client.ReplaceRange(new TextInputRange(adjustedEnd, end), string.Empty);
        }
    }

    /// <summary>
    /// 用客户端提供的插入点矩形求离点最近的文档下标。布局信息完全由客户端给出；
    /// 折行、双向文本与尚未布局时只是按插入点矩形顺序的近似。
    /// </summary>
    public static int CharacterIndexAtPoint(ITextInputClient client, Point point)
    {
        int length = Math.Max(0, client.Length);
        if (length == 0) return 0;

        int lo = 0, hi = length;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (CompareCaret(client.GetTextBounds(TextInputRange.Caret(mid)), point) < 0) lo = mid + 1;
            else hi = mid;
        }
        if (lo > 0)
        {
            float previous = Distance(client.GetTextBounds(TextInputRange.Caret(lo - 1)), point);
            float current = Distance(client.GetTextBounds(TextInputRange.Caret(lo)), point);
            if (previous <= current) return lo - 1;
        }
        return lo;
    }

    static int CompareCaret(Rect caret, Point point)
    {
        if (!caret.IsFinite) return 0;
        float height = Math.Max(caret.Height, 1f);
        if (point.Y < caret.Y) return 1;
        if (point.Y > caret.Y + height) return -1;
        return caret.X.CompareTo(point.X);
    }

    static float Distance(Rect caret, Point point)
    {
        float dx = point.X < caret.X ? caret.X - point.X : point.X > caret.Right ? point.X - caret.Right : 0f;
        float dy = point.Y < caret.Y ? caret.Y - point.Y : point.Y > caret.Bottom ? point.Y - caret.Bottom : 0f;
        return dx + dy;
    }
}

/// <summary>一段连续上下文中选区的相对位置与文档绝对偏移。</summary>
internal readonly struct MobileSurroundingText
{
    public MobileSurroundingText(string text, int selectionStart, int selectionEnd, int offset)
    {
        Text = text;
        SelectionStart = selectionStart;
        SelectionEnd = selectionEnd;
        Offset = offset;
    }

    public string Text { get; }
    public int SelectionStart { get; }
    public int SelectionEnd { get; }
    public int Offset { get; }
}
