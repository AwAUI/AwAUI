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

    /// <summary>返回 <paramref name="index"/> 之后最近的字素边界；越界时取文档端点（零子串分配）。</summary>
    public static int NextGraphemeBoundary(string text, int index)
    {
        text ??= string.Empty;
        if (index >= text.Length) return text.Length;
        if (index < 0) return 0;
        ReadOnlySpan<char> span = text.AsSpan();
        int pos = FindGraphemeStart(span, index);
        int len = StringInfo.GetNextTextElementLength(span.Slice(pos));
        return Math.Min(text.Length, pos + Math.Max(1, len));
    }

    /// <summary>返回 <paramref name="index"/> 之前最近的字素边界；越界时取文档端点（零子串分配）。</summary>
    public static int PreviousGraphemeBoundary(string text, int index)
    {
        text ??= string.Empty;
        if (index <= 0) return 0;
        if (index > text.Length) return text.Length;
        ReadOnlySpan<char> span = text.AsSpan();
        int pos = FindPreviousGraphemeStart(span, index);
        return pos;
    }

    /// <summary>
    /// 按可见字符（字素簇）移动 <paramref name="offset"/> 步（单遍扫描零分配）。无法完整移动到文档内位置时返回 null；
    /// 这对应 iOS <c>positionFromPosition:offset:</c> 失败时返回 nil 的约定。
    /// </summary>
    public static int? MoveByGraphemes(string text, int position, int offset)
    {
        text ??= string.Empty;
        int length = text.Length;
        if (position < 0 || position > length) return null;
        if (offset == 0) return position;

        ReadOnlySpan<char> span = text.AsSpan();
        if (offset > 0)
        {
            int pos = position;
            // 若起点在某个字素簇中间，先对齐到该簇起点，保持与原 NextGraphemeBoundary 一致
            if (pos > 0 && pos < length && IsPotentialClusterContinuation(span, pos))
            {
                int aligned = FindGraphemeStart(span, pos);
                if (aligned < pos)
                {
                    int stepLen = Math.Max(1, StringInfo.GetNextTextElementLength(span.Slice(aligned)));
                    pos = Math.Min(length, aligned + stepLen);
                    offset--;
                }
            }
            while (offset > 0)
            {
                if (pos >= length) return null;
                int stepLen = Math.Max(1, StringInfo.GetNextTextElementLength(span.Slice(pos)));
                pos = Math.Min(length, pos + stepLen);
                offset--;
            }
            return pos;
        }
        else
        {
            int steps = -offset;
            int pos = position;
            while (steps > 0)
            {
                if (pos <= 0) return null;
                pos = FindPreviousGraphemeStart(span, pos);
                steps--;
            }
            return pos;
        }
    }

    /// <summary>在 <paramref name="span"/> 中找到包含 <paramref name="index"/> 的字素簇起始下标。</summary>
    static int FindGraphemeStart(ReadOnlySpan<char> span, int index)
    {
        // ASCII 非控制/非组合快路径：普通可打印 ASCII 字符在周围无组合标记时自身即是完整字素起点
        if (index < span.Length && IsSimpleAsciiBoundary(span, index))
            return index;

        // 向前寻找安全的局部扫描锚点（最多回退到前一个干净 ASCII 边界或文档开头），避免长文档 O(N) 重扫
        int scanStart = FindSafeScanAnchor(span, index);
        int pos = scanStart;
        while (pos < span.Length)
        {
            int len = Math.Max(1, StringInfo.GetNextTextElementLength(span.Slice(pos)));
            int end = pos + len;
            if (index < end) return pos;
            pos = end;
        }
        return span.Length;
    }

    /// <summary>在 <paramref name="span"/> 中找到严格位于 <paramref name="index"/> 之前的最近字素簇起点。</summary>
    static int FindPreviousGraphemeStart(ReadOnlySpan<char> span, int index)
    {
        if (index <= 0) return 0;
        // 常见纯 ASCII 快路径：index-1 与 index 处均为普通可打印 ASCII 且非 \r\n 组合
        char prev = span[index - 1];
        if (prev >= 0x20 && prev <= 0x7E)
        {
            // 若 index 处不是组合/扩展标记，且 prev 自身是纯 ASCII，则 [index-1, index) 是单个字素
            if (index == span.Length || (span[index] >= 0x20 && span[index] <= 0x7E))
                return index - 1;
        }

        int scanStart = FindSafeScanAnchor(span, index - 1);
        int pos = scanStart;
        while (pos < span.Length)
        {
            int len = Math.Max(1, StringInfo.GetNextTextElementLength(span.Slice(pos)));
            int end = pos + len;
            if (index <= end) return pos;
            pos = end;
        }
        return 0;
    }

    static bool IsSimpleAsciiBoundary(ReadOnlySpan<char> span, int index)
    {
        char c = span[index];
        if (c < 0x20 || c > 0x7E) return false;
        if (index > 0)
        {
            char prev = span[index - 1];
            if (prev < 0x20 || prev > 0x7E) return false;
        }
        return true;
    }

    static bool IsPotentialClusterContinuation(ReadOnlySpan<char> span, int index)
    {
        char c = span[index];
        char prev = span[index - 1];
        return c < 0x20 || c > 0x7E || prev < 0x20 || prev > 0x7E;
    }

    /// <summary>
    /// 从 <paramref name="index"/> 向前寻找安全的字素扫描起点：遇到连续两个普通可打印 ASCII 字符时，
    /// 后一个字符必然是字素簇边界，可 O(1) 截断回扫；遇复杂 Emoji / Regional Indicator 序列时继续回退。
    /// </summary>
    static int FindSafeScanAnchor(ReadOnlySpan<char> span, int index)
    {
        int i = Math.Min(index, span.Length - 1);
        while (i > 0)
        {
            char cur = span[i];
            if (cur >= 0x20 && cur <= 0x7E)
            {
                char prev = span[i - 1];
                if (prev >= 0x20 && prev <= 0x7E)
                    return i;
            }
            i--;
        }
        return 0;
    }

    // ------------------------------------------------------------ 局部窗口客户端重载（避免大文档整篇拷贝）

    const int DefaultWindowMargin = 64;

    /// <summary>直接从 <see cref="ITextInputClient"/> 局部窗口计算退格删除范围（大文档 O(1)，零全量拷贝）。</summary>
    public static TextInputRange DeleteBackwardRange(ITextInputClient client)
    {
        int length = Math.Max(0, client.Length);
        var sel = client.Selection.Clamp(length);
        if (!sel.IsEmpty || sel.Start <= 0) return sel.IsEmpty ? TextInputRange.Caret(0) : sel;
        int start = PreviousGraphemeBoundary(client, sel.Start);
        return new TextInputRange(start, sel.Start);
    }

    /// <summary>
    /// 在客户端执行一次退格删除：若当前存在活动 IME 组合且选区位于组合内，直接缩短预编辑文本而不强行提交或重置输入法；
    /// 否则删除选区或光标前一个字素簇。
    /// </summary>
    public static bool DeleteBackward(ITextInputClient client)
    {
        if (client is null || client.Options.IsReadOnly) return false;
        int length = Math.Max(0, client.Length);
        var sel = client.Selection.Clamp(length);

        if (client.Composition is { } rawComp)
        {
            var comp = rawComp.Clamp(length);
            if (!comp.IsEmpty && sel.Start >= comp.Start && sel.End <= comp.End)
            {
                string compText = client.GetText(comp);
                int relStart = Math.Clamp(sel.Start - comp.Start, 0, compText.Length);
                int relEnd = Math.Clamp(sel.End - comp.Start, relStart, compText.Length);
                if (relStart != relEnd)
                {
                    string updated = string.Concat(compText.AsSpan(0, relStart), compText.AsSpan(relEnd));
                    client.SetComposition(updated, TextInputRange.Caret(relStart));
                    return true;
                }
                if (relStart > 0)
                {
                    int prev = PreviousGraphemeBoundary(compText, relStart);
                    string updated = string.Concat(compText.AsSpan(0, prev), compText.AsSpan(relStart));
                    client.SetComposition(updated, TextInputRange.Caret(prev));
                    return true;
                }
            }
        }

        var range = DeleteBackwardRange(client);
        if (range.IsEmpty) return false;
        client.ReplaceRange(range, string.Empty);
        return true;
    }

    /// <summary>判断单行输入框收到的文本是否为软键盘回车提交（<c>\n</c> / <c>\r</c> / <c>\r\n</c>）。</summary>
    public static bool IsSingleLineReturnText(ITextInputClient client, string? text) =>
        client is not null
        && !client.Options.Multiline
        && (text == "\n" || text == "\r" || text == "\r\n");

    /// <summary>直接从 <see cref="ITextInputClient"/> 局部窗口计算前向删除范围（大文档 O(1)，零全量拷贝）。</summary>
    public static TextInputRange DeleteForwardRange(ITextInputClient client)
    {
        int length = Math.Max(0, client.Length);
        var sel = client.Selection.Clamp(length);
        if (!sel.IsEmpty || sel.End >= length) return sel.IsEmpty ? TextInputRange.Caret(length) : sel;
        int end = NextGraphemeBoundary(client, sel.End);
        return new TextInputRange(sel.End, end);
    }

    /// <summary>从客户端局部窗口求 <paramref name="index"/> 之后的最近字素边界。</summary>
    public static int NextGraphemeBoundary(ITextInputClient client, int index)
    {
        int length = Math.Max(0, client.Length);
        if (index >= length) return length;
        if (index < 0) return 0;
        int winStart = Math.Max(0, index - DefaultWindowMargin);
        int winEnd = Math.Min(length, index + DefaultWindowMargin);
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        int localNext = NextGraphemeBoundary(slice, index - winStart);
        if (winEnd < length && localNext >= slice.Length)
        {
            // 极长 Emoji/ZWJ 序列跨过窗口右界：退回完整窗口
            string full = client.GetText(new TextInputRange(0, length));
            return NextGraphemeBoundary(full, index);
        }
        return winStart + localNext;
    }

    /// <summary>从客户端局部窗口求 <paramref name="index"/> 之前的最近字素边界。</summary>
    public static int PreviousGraphemeBoundary(ITextInputClient client, int index)
    {
        int length = Math.Max(0, client.Length);
        if (index <= 0) return 0;
        if (index > length) return length;
        int winStart = Math.Max(0, index - DefaultWindowMargin);
        int winEnd = Math.Min(length, index + 16);
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        int localPrev = PreviousGraphemeBoundary(slice, index - winStart);
        if (winStart > 0 && localPrev == 0)
        {
            string full = client.GetText(new TextInputRange(0, length));
            return PreviousGraphemeBoundary(full, index);
        }
        return winStart + localPrev;
    }

    /// <summary>从客户端局部窗口按字素簇移动 <paramref name="offset"/> 步。</summary>
    public static int? MoveByGraphemes(ITextInputClient client, int position, int offset)
    {
        int length = Math.Max(0, client.Length);
        if (position < 0 || position > length) return null;
        if (offset == 0) return position;
        // 每字素最多预估 4 UTF-16 码元 + 安全边界；超出窗口再退回全文
        int absSteps = Math.Abs(offset);
        if (absSteps > 512)
            return MoveByGraphemes(client.GetText(new TextInputRange(0, length)), position, offset);

        int radius = Math.Max(DefaultWindowMargin, absSteps * 4 + DefaultWindowMargin);
        int winStart = Math.Max(0, position - (offset < 0 ? radius : DefaultWindowMargin));
        int winEnd = Math.Min(length, position + (offset > 0 ? radius : DefaultWindowMargin));
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        var local = MoveByGraphemes(slice, position - winStart, offset);
        if (local is null)
        {
            if ((offset > 0 && winEnd < length) || (offset < 0 && winStart > 0))
                return MoveByGraphemes(client.GetText(new TextInputRange(0, length)), position, offset);
            return null;
        }
        if ((offset < 0 && winStart > 0 && local.Value == 0)
            || (offset > 0 && winEnd < length && local.Value >= slice.Length))
        {
            return MoveByGraphemes(client.GetText(new TextInputRange(0, length)), position, offset);
        }
        return winStart + local.Value;
    }

    /// <summary>从客户端局部窗口执行带方向移动。</summary>
    public static int MoveInDirection(ITextInputClient client, int position, bool forward, int offset)
    {
        int signed = forward ? Math.Max(0, offset) : -Math.Max(0, offset);
        return MoveByGraphemes(client, position, signed) ?? (forward ? Math.Max(0, client.Length) : 0);
    }

    /// <summary>从客户端局部窗口求包含 <paramref name="offset"/> 的字素簇范围。</summary>
    public static TextInputRange GraphemeRangeAt(ITextInputClient client, int offset)
    {
        int length = Math.Max(0, client.Length);
        if (length == 0) return new TextInputRange(0, 0);
        int winStart = Math.Max(0, offset - DefaultWindowMargin);
        int winEnd = Math.Min(length, offset + DefaultWindowMargin);
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        var local = GraphemeRangeAt(slice, offset - winStart);
        if ((winStart > 0 && local.Start == 0) || (winEnd < length && local.End >= slice.Length))
            return GraphemeRangeAt(client.GetText(new TextInputRange(0, length)), offset);
        return new TextInputRange(winStart + local.Start, winStart + local.End);
    }

    /// <summary>从客户端局部窗口求 <paramref name="offset"/> 所在词的范围。</summary>
    public static TextInputRange WordRangeAt(ITextInputClient client, int offset)
    {
        int length = Math.Max(0, client.Length);
        if (length == 0) return new TextInputRange(0, 0);
        const int wordMargin = 128;
        int winStart = Math.Max(0, offset - wordMargin);
        int winEnd = Math.Min(length, offset + wordMargin);
        string slice = client.GetText(new TextInputRange(winStart, winEnd));
        var local = WordRangeAt(slice, offset - winStart);
        if ((winStart > 0 && local.Start == 0) || (winEnd < length && local.End >= slice.Length))
            return WordRangeAt(client.GetText(new TextInputRange(0, length)), offset);
        return new TextInputRange(winStart + local.Start, winStart + local.End);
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
        ReadOnlySpan<char> span = text.AsSpan();
        int start = FindGraphemeStart(span, index);
        if (start >= text.Length) return new TextInputRange(text.Length, text.Length);
        int len = Math.Max(1, StringInfo.GetNextTextElementLength(span.Slice(start)));
        return new TextInputRange(start, Math.Min(text.Length, start + len));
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

    /// <summary>前向删除（Delete 键）范围：优先删除选区；插入点处删除后一个完整字素簇。</summary>
    public static TextInputRange DeleteForwardRange(string text, TextInputRange selection)
    {
        int length = text?.Length ?? 0;
        var sel = selection.Clamp(length);
        if (!sel.IsEmpty) return sel;
        int end = NextGraphemeBoundary(text ?? string.Empty, sel.End);
        return new TextInputRange(sel.End, end);
    }

    /// <summary>按偏移定位所在词的范围（用于移动端长按选词）。空白或标点退回单个字素簇。</summary>
    public static TextInputRange WordRangeAt(string text, int offset)
    {
        text ??= string.Empty;
        if (text.Length == 0) return new TextInputRange(0, 0);
        int index = ClampOffset(offset, text.Length - 1);
        if (!IsWordChar(text[index]))
        {
            if (index > 0 && IsWordChar(text[index - 1]))
                index--;
            else
                return GraphemeRangeAt(text, index);
        }

        int start = index;
        while (start > 0 && IsWordChar(text[start - 1])) start--;
        int end = index + 1;
        while (end < text.Length && IsWordChar(text[end])) end++;
        return new TextInputRange(start, end);
    }

    static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>是否允许从客户端复制选中文本（密码框或空选区不允许）。</summary>
    public static bool CanCopy(ITextInputClient? client) =>
        client is not null
        && !client.Options.IsPassword
        && !client.Selection.Clamp(client.Length).IsEmpty;

    /// <summary>是否允许剪切选中文本（密码框、只读或空选区不允许）。</summary>
    public static bool CanCut(ITextInputClient? client) =>
        client is not null
        && !client.Options.IsPassword
        && !client.Options.IsReadOnly
        && !client.Selection.Clamp(client.Length).IsEmpty;

    /// <summary>是否允许粘贴文本（只读或剪贴板无文本时不允许）。</summary>
    public static bool CanPaste(ITextInputClient? client, bool clipboardHasText) =>
        client is not null && !client.Options.IsReadOnly && clipboardHasText;

    /// <summary>是否显示「全选」动作（文档非空且尚未全选）。</summary>
    public static bool CanSelectAll(ITextInputClient? client)
    {
        if (client is null || client.Length <= 0) return false;
        var sel = client.Selection.Clamp(client.Length);
        return !(sel.Start == 0 && sel.End == client.Length);
    }

    /// <summary>复制当前选区文本；不允许或为空时返回 false。</summary>
    public static bool TryCopySelection(ITextInputClient client, out string text)
    {
        if (!CanCopy(client))
        {
            text = string.Empty;
            return false;
        }
        var sel = client.Selection.Clamp(client.Length);
        text = client.GetText(sel);
        return text.Length > 0;
    }

    /// <summary>剪切当前选区文本并删除对应范围；不允许或为空时返回 false。</summary>
    public static bool TryCutSelection(ITextInputClient client, out string text)
    {
        if (!CanCut(client))
        {
            text = string.Empty;
            return false;
        }
        var sel = client.Selection.Clamp(client.Length);
        text = client.GetText(sel);
        if (text.Length == 0) return false;
        client.ReplaceRange(sel, string.Empty);
        return true;
    }

    /// <summary>向客户端粘贴文本；只读或空文本时返回 false。</summary>
    public static bool PasteText(ITextInputClient client, string? text)
    {
        if (client is null || client.Options.IsReadOnly || string.IsNullOrEmpty(text))
            return false;
        string limited = Clipboard.LimitLength(text!);
        if (client.Composition is not null)
        {
            client.Commit(limited);
        }
        else
        {
            var sel = client.Selection.Clamp(client.Length);
            client.ReplaceRange(sel, limited);
        }
        return true;
    }

    /// <summary>全选客户端文档。</summary>
    public static bool SelectAll(ITextInputClient client)
    {
        if (client is null || client.Length <= 0) return false;
        client.Selection = new TextInputRange(0, client.Length);
        return true;
    }

    /// <summary>
    /// Android <c>InputConnection.setComposingRegion</c>：把已有文档区间 <c>[start, end)</c> 转为预编辑组合区。
    /// 密码框、只读框或空区间返回 false。
    /// </summary>
    public static bool SetComposingRegion(ITextInputClient client, int start, int end)
    {
        if (client is null || client.Options.IsPassword || client.Options.IsReadOnly)
            return false;

        if (client.Composition is { } existing)
        {
            string existingText = client.GetText(existing);
            client.Commit(existingText);
        }

        var region = new TextInputRange(start, end).Clamp(client.Length);
        if (region.IsEmpty) return false;

        string text = client.GetText(region);
        client.Selection = region;
        client.SetComposition(text, TextInputRange.Caret(text.Length));
        return true;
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
