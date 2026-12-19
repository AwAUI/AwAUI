using System;
using System.Collections.Generic;
using AwAUI.Unicode;

namespace AwAUI.Linux.Shared;

// AT-SPI2 Text 接口的纯逻辑（X11 / Wayland 无障碍桥共用）：偏移换算与按字符 / 单词 / 句子 / 行取文本。
//
// 偏移约定：AT-SPI 的偏移以“字符”计，即 Unicode 码位（at-spi2-atk / GTK 用 UTF-8 字符下标，Orca 用 Python str 下标，
// 两者都是码位）。快照里的文本与选区是 UTF-16 下标，所以 Text / EditableText 的全部入参出参以及 text-changed /
// text-caret-moved 事件都在这里换算为码位；代理对算一个字符，换算结果永远不会落在代理对中间。孤立代理按一个字符计。
//
// 分段沿用 AwAUI.Unicode（UAX #29 字素簇 / 单词 / 句子，UAX #14 与 UAX #9 的字符属性），不另写断行规则：
// - 字符（CHAR）按扩展字素簇：组合附加符、emoji ZWJ 序列、旗帜不会被拆开（GetCharacterAtOffset 仍返回单个码位）。
// - 单词只认“像词”的段（含字母、数字或表意文字），空白与标点归入相邻单位；中日文表意文字逐字成词（没有词典断词）。
// - 行：快照里没有排版后的行信息（AccessibilityNodeSnapshot 只有整体 Bounds），因此只按硬换行切分——
//   UAX #14 的强制换行字符（LF、CR、CRLF、NEL、VT、FF、U+2028、U+2029）。自动折行产生的视觉行不会被区分。
// - 段落：按 UAX #9 的段落分隔符（Bidi_Class=B：LF、CR、CRLF、NEL、U+2029 等）切分；U+2028 只分行不分段。

/// <summary>AT-SPI <c>AtspiTextBoundaryType</c>（GetTextAtOffset / Before / After 的边界类型）。</summary>
internal static class LinuxAtSpiTextBoundary
{
    public const uint Char = 0;
    public const uint WordStart = 1;
    public const uint WordEnd = 2;
    public const uint SentenceStart = 3;
    public const uint SentenceEnd = 4;
    public const uint LineStart = 5;
    public const uint LineEnd = 6;
}

/// <summary>AT-SPI <c>AtspiTextGranularity</c>（GetStringAtOffset 的粒度）。</summary>
internal static class LinuxAtSpiTextGranularity
{
    public const uint Char = 0;
    public const uint Word = 1;
    public const uint Sentence = 2;
    public const uint Line = 3;
    public const uint Paragraph = 4;
}

/// <summary>一段文本及其码位范围 [<see cref="Start"/>, <see cref="End"/>)；对应 D-Bus 返回值 <c>(sii)</c>。</summary>
internal readonly record struct LinuxAtSpiTextRange(string Text, int Start, int End)
{
    /// <summary>越界、空文本或未知边界类型时的结果：空串，偏移 0 / 0。</summary>
    public static LinuxAtSpiTextRange Empty => new("", 0, 0);
}

/// <summary>AT-SPI Text 的码位偏移换算与边界查询（纯函数，单测覆盖）。</summary>
internal static class LinuxAtSpiText
{
    // ---------------------------------------------------------------- 偏移换算

    /// <summary>字符数（码位数）：Text.CharacterCount。</summary>
    public static int Length(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        int count = 0;
        for (int i = 0; i < text.Length; count++)
        {
            CodePoint.Decode(text.AsSpan(), i, out int len);
            i += len;
        }
        return count;
    }

    /// <summary>码位偏移 → UTF-16 下标；收敛到 [0, text.Length]。</summary>
    public static int ToUtf16(string text, int offset)
    {
        if (offset <= 0) return 0;
        int i = 0;
        for (int count = 0; count < offset && i < text.Length; count++)
        {
            CodePoint.Decode(text.AsSpan(), i, out int len);
            i += len;
        }
        return i;
    }

    /// <summary>UTF-16 下标 → 码位偏移；收敛到文本范围，落在代理对中间时取该对的起点。</summary>
    public static int ToCodePoints(string text, int index)
    {
        index = CodePoint.AlignToStart(text.AsSpan(), Math.Max(0, Math.Min(index, text.Length)));
        int count = 0;
        for (int i = 0; i < index; count++)
        {
            CodePoint.Decode(text.AsSpan(), i, out int len);
            i += len;
        }
        return count;
    }

    /// <summary>
    /// Text.GetText 的切片（码位偏移）：<paramref name="end"/> 为 -1（或越界）表示到末尾，起点收敛到文本范围。
    /// </summary>
    public static string Slice(string text, int start, int end)
    {
        if (text.Length == 0) return "";
        int from = ToUtf16(text, start);
        int to = end < 0 ? text.Length : ToUtf16(text, end);
        return to <= from ? "" : text.Substring(from, to - from);
    }

    /// <summary>Text.GetCharacterAtOffset：码位偏移处的码位（代理对返回完整码位），越界为 -1。</summary>
    public static int CharacterAt(string text, int offset)
    {
        if (offset < 0) return -1;
        int index = ToUtf16(text, offset);
        return index < text.Length ? CodePoint.Decode(text.AsSpan(), index) : -1;
    }

    // ---------------------------------------------------------------- 边界查询

    /// <summary>
    /// Text.GetTextAtOffset：包含 <paramref name="offset"/> 的单位。语义同 <c>atk_text_get_text_at_offset</c>：
    /// WORD_START 从所在单词的起点到下一个单词的起点（带上其后的空白与标点），WORD_END 从上一个单词的终点到本单词的终点；
    /// 句子与行同理。偏移等于文本长度时取最后一个单位（CHAR 与以硬换行结尾时的 LINE_START 为末尾的空单位）。
    /// </summary>
    public static LinuxAtSpiTextRange TextAtOffset(string text, int offset, uint boundary)
    {
        if (!TryUnits(text, offset, boundary, out var units, out int index)) return LinuxAtSpiTextRange.Empty;
        return Range(text, units.At(index));
    }

    /// <summary>Text.GetTextBeforeOffset：紧挨在 <see cref="TextAtOffset"/> 那个单位之前的单位；已在开头时为空串 (0, 0)。</summary>
    public static LinuxAtSpiTextRange TextBeforeOffset(string text, int offset, uint boundary)
    {
        if (!TryUnits(text, offset, boundary, out var units, out int index)) return LinuxAtSpiTextRange.Empty;
        var (start, _) = units.At(index);
        int i = units.Boundaries.BinarySearch(start);
        return i <= 0 ? Range(text, (0, 0)) : Range(text, (units.Boundaries[i - 1], start));
    }

    /// <summary>Text.GetTextAfterOffset：紧跟在 <see cref="TextAtOffset"/> 那个单位之后的单位；已在末尾时为空串 (长度, 长度)。</summary>
    public static LinuxAtSpiTextRange TextAfterOffset(string text, int offset, uint boundary)
    {
        if (!TryUnits(text, offset, boundary, out var units, out int index)) return LinuxAtSpiTextRange.Empty;
        var (_, end) = units.At(index);
        if (end >= text.Length) return Range(text, (text.Length, text.Length));
        int i = units.Boundaries.BinarySearch(end);
        return Range(text, (end, units.Boundaries[i + 1]));
    }

    /// <summary>
    /// Text.GetStringAtOffset。语义同 <c>atk_text_get_string_at_offset</c>：CHAR 为该处的字素簇；
    /// WORD / SENTENCE 在单位内时返回该单位，否则（处于空白、标点或末尾）返回其前一个单位，两侧的空白不计入；
    /// LINE / PARAGRAPH 返回所在行 / 段落的内容（不含换行符）。前面没有单位时为偏移处的空串。
    /// </summary>
    public static LinuxAtSpiTextRange StringAtOffset(string text, int offset, uint granularity)
    {
        if (text.Length == 0 || offset < 0 || offset > Length(text)) return LinuxAtSpiTextRange.Empty;
        int index = ToUtf16(text, offset);
        int n = text.Length;
        switch (granularity)
        {
            case LinuxAtSpiTextGranularity.Char:
            {
                if (index >= n) return Range(text, (n, n));
                var cluster = TextSegmenter.GetGraphemeAt(text.AsSpan(), index);
                return Range(text, (cluster.Start, cluster.End));
            }
            case LinuxAtSpiTextGranularity.Word:
                return Range(text, AtOrBefore(Words(text), index));
            case LinuxAtSpiTextGranularity.Sentence:
                return Range(text, AtOrBefore(Sentences(text), index));
            case LinuxAtSpiTextGranularity.Line:
            case LinuxAtSpiTextGranularity.Paragraph:
            {
                var lines = Lines(text, granularity == LinuxAtSpiTextGranularity.Paragraph);
                var line = lines[LineIndex(lines, index)];
                return Range(text, (line.Start, line.ContentEnd));
            }
            default:
                return LinuxAtSpiTextRange.Empty;
        }
    }

    // ---------------------------------------------------------------- 分段（UTF-16 下标）

    /// <summary>某种边界类型切出的单位：相邻边界之间各是一个单位（边界升序、含 0 与文本长度）。</summary>
    readonly struct Units
    {
        public Units(List<int> boundaries, int length, bool emptyAtEnd)
        {
            Boundaries = boundaries;
            Length = length;
            EmptyAtEnd = emptyAtEnd;
        }

        public List<int> Boundaries { get; }

        public int Length { get; }

        /// <summary>文本末尾是否有一个空单位（CHAR；以硬换行结尾时 LINE_START 的最后一个空行）。</summary>
        public bool EmptyAtEnd { get; }

        /// <summary>包含 UTF-16 下标 <paramref name="index"/> 的单位。</summary>
        public (int Start, int End) At(int index)
        {
            var b = Boundaries;
            if (index >= Length) return EmptyAtEnd ? (Length, Length) : (b[b.Count - 2], Length);
            int i = b.BinarySearch(index);
            if (i < 0) i = ~i - 1;
            return (b[i], b[i + 1]);
        }
    }

    static bool TryUnits(string text, int offset, uint boundary, out Units units, out int index)
    {
        units = default;
        index = 0;
        if (text.Length == 0 || offset < 0 || boundary > LinuxAtSpiTextBoundary.LineEnd) return false;
        if (offset > Length(text)) return false;
        index = ToUtf16(text, offset);
        units = Build(text, boundary);
        return true;
    }

    static Units Build(string text, uint boundary)
    {
        int n = text.Length;
        var b = new List<int> { 0 };
        bool emptyAtEnd = false;
        switch (boundary)
        {
            case LinuxAtSpiTextBoundary.Char:
                foreach (var g in TextSegmenter.EnumerateGraphemes(text.AsSpan())) Add(b, g.End);
                emptyAtEnd = true;
                break;
            case LinuxAtSpiTextBoundary.WordStart:
                foreach (var w in Words(text)) Add(b, w.Start);
                break;
            case LinuxAtSpiTextBoundary.WordEnd:
                foreach (var w in Words(text)) Add(b, w.End);
                break;
            case LinuxAtSpiTextBoundary.SentenceStart:
                foreach (var s in TextSegmenter.EnumerateSentences(text.AsSpan())) Add(b, s.Start);
                break;
            case LinuxAtSpiTextBoundary.SentenceEnd:
                foreach (var s in Sentences(text)) Add(b, s.End);
                break;
            case LinuxAtSpiTextBoundary.LineStart:
            {
                var lines = Lines(text, paragraphs: false);
                foreach (var line in lines) Add(b, line.Start);
                // 以硬换行结尾：末尾还有一个空行，它的起点就是文本长度
                emptyAtEnd = lines.Count > 1 && lines[lines.Count - 1].Start == n;
                break;
            }
            case LinuxAtSpiTextBoundary.LineEnd:
                foreach (var line in Lines(text, paragraphs: false)) Add(b, line.ContentEnd);
                break;
        }
        Add(b, n);
        return new Units(b, n, emptyAtEnd);
    }

    static void Add(List<int> boundaries, int position)
    {
        if (position > boundaries[boundaries.Count - 1]) boundaries.Add(position);
    }

    static LinuxAtSpiTextRange Range(string text, (int Start, int End) range) =>
        new(text.Substring(range.Start, range.End - range.Start),
            ToCodePoints(text, range.Start), ToCodePoints(text, range.End));

    /// <summary>像词的段（UAX #29 单词段中含字母、数字或表意文字的那些）。</summary>
    static List<(int Start, int End)> Words(string text)
    {
        var result = new List<(int, int)>();
        foreach (var w in TextSegmenter.EnumerateWords(text.AsSpan()))
            if (w.IsWordLike) result.Add((w.Start, w.End));
        return result;
    }

    /// <summary>句子（UAX #29），去掉句末的空白与段落分隔符（SB 的 Sp / Sep / CR / LF）；全是空白的段被跳过。</summary>
    static List<(int Start, int End)> Sentences(string text)
    {
        var result = new List<(int, int)>();
        foreach (var s in TextSegmenter.EnumerateSentences(text.AsSpan()))
        {
            int end = s.End;
            while (end > s.Start)
            {
                int cp = CodePoint.DecodeBefore(text.AsSpan(), end, out int len);
                var sb = UnicodeData.GetSentenceBreak(cp);
                if (sb != SentenceBreak.Sp && sb != SentenceBreak.Sep && sb != SentenceBreak.CR && sb != SentenceBreak.LF) break;
                end -= len;
            }
            if (end > s.Start) result.Add((s.Start, end));
        }
        return result;
    }

    /// <summary>包含 <paramref name="index"/> 的段；不在任何段内时取它之前的最后一段；都没有时为该处的空范围。</summary>
    static (int Start, int End) AtOrBefore(List<(int Start, int End)> segments, int index)
    {
        (int Start, int End) result = (index, index);
        for (int i = 0; i < segments.Count; i++)
        {
            var s = segments[i];
            if (s.Start > index) break;
            result = s;
            if (index < s.End) break;
        }
        return result;
    }

    /// <summary>一行（或一段）：内容 [<see cref="Start"/>, <see cref="ContentEnd"/>)，换行符之后的下一行从 <see cref="Next"/> 开始。</summary>
    readonly record struct Line(int Start, int ContentEnd, int Next);

    /// <summary>
    /// 按硬换行（<paramref name="paragraphs"/> 为 false：UAX #14 的 BK / CR / LF / NL）或段落分隔符
    /// （true：UAX #9 的 Bidi_Class=B）切分；CRLF 算一个分隔符。以分隔符结尾时末尾还有一个空行。至少一行。
    /// </summary>
    static List<Line> Lines(string text, bool paragraphs)
    {
        var lines = new List<Line>();
        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            int cp = CodePoint.Decode(text.AsSpan(), i, out int len);
            if (!IsSeparator(cp, paragraphs))
            {
                i += len;
                continue;
            }
            int next = i + len;
            if (cp == '\r' && next < text.Length && text[next] == '\n') next++;
            lines.Add(new Line(start, i, next));
            start = i = next;
        }
        lines.Add(new Line(start, text.Length, text.Length));
        return lines;
    }

    static bool IsSeparator(int cp, bool paragraphs)
    {
        if (paragraphs) return UnicodeData.GetBidiClass(cp) == BidiClass.B;
        var lb = UnicodeData.GetLineBreakClass(cp);
        return lb == LineBreakClass.BK || lb == LineBreakClass.CR || lb == LineBreakClass.LF || lb == LineBreakClass.NL;
    }

    /// <summary>包含 <paramref name="index"/> 的行：起点 ≤ index &lt; 下一行起点；在文本末尾时为最后一行。</summary>
    static int LineIndex(List<Line> lines, int index)
    {
        for (int i = 0; i < lines.Count - 1; i++)
            if (index < lines[i].Next) return i;
        return lines.Count - 1;
    }
}
