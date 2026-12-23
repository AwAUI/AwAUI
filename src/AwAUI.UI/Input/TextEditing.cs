using System;
using System.Text;
using AwAUI.Unicode;

namespace AwAUI.UI;

/// <summary>
/// 与布局无关的文本编辑辅助：字素簇与词边界、单行文本清洗、密码掩码与显示下标的换算。
/// <para>
/// 编辑命令可能在两帧之间连续到达（布局还没有更新），所以边界直接从文本计算，不依赖段落布局；
/// 分段规则与布局共用 <see cref="TextSegmenter"/>，光标、删除与选词因此和排版一致。
/// </para>
/// </summary>
internal static class TextEditing
{
    /// <summary>把下标限制到 [0, Length] 并移出代理对中间。</summary>
    public static int Snap(string s, int offset)
    {
        if (offset <= 0) return 0;
        if (offset >= s.Length) return s.Length;
        if (char.IsLowSurrogate(s[offset]) && char.IsHighSurrogate(s[offset - 1])) offset--;
        return offset;
    }

    /// <summary>下一个字素簇边界（<paramref name="offset"/> 之后），规则与 <c>TextLayout</c> 相同（UAX #29）。</summary>
    public static int NextGrapheme(string s, int offset) => TextSegmenter.GetNextGraphemeBoundary(s.AsSpan(), Snap(s, offset));

    /// <summary>上一个字素簇边界（<paramref name="offset"/> 之前）。</summary>
    public static int PreviousGrapheme(string s, int offset) => TextSegmenter.GetPreviousGraphemeBoundary(s.AsSpan(), Snap(s, offset));

    enum WordClass : byte { Word, Space, Punct, NewLine }

    /// <summary>
    /// 枚举编辑用的词：UAX #29 单词段，另把相邻的空白段、相邻的标点段各自并成一段（<c>...</c>、连续空格一次跨过）。换行符单独成段。
    /// </summary>
    ref struct WordRuns
    {
        readonly ReadOnlySpan<char> _text;
        readonly int _origin;
        WordEnumerator _words;
        bool _pending;

        public WordRuns(ReadOnlySpan<char> text, int origin)
        {
            _text = text.Slice(origin);
            _origin = origin;
            _words = TextSegmenter.EnumerateWords(_text);
            _pending = _words.MoveNext();
            Start = End = origin;
            Class = default;
        }

        public int Start { get; private set; }
        public int End { get; private set; }
        public WordClass Class { get; private set; }

        public bool MoveNext()
        {
            if (!_pending) return false;
            var w = _words.Current;
            Start = _origin + w.Start;
            End = _origin + w.End;
            Class = Classify(w);
            while ((_pending = _words.MoveNext()) && Class is WordClass.Space or WordClass.Punct && Classify(_words.Current) == Class)
                End = _origin + _words.Current.End;
            return true;
        }

        readonly WordClass Classify(in WordSegment w)
        {
            if (w.IsWordLike) return WordClass.Word;
            int cp = CodePoint.Decode(_text, w.Start, out _);
            if (IsNewLine(cp)) return WordClass.NewLine;
            return UnicodeData.IsWhiteSpace(cp) ? WordClass.Space : WordClass.Punct;
        }
    }

    static bool IsNewLine(int cp) => cp is '\n' or '\r' or 0x2028 or 0x2029;

    /// <summary>不晚于 <paramref name="offset"/> 的行首（换行符之后）：词边界不跨越换行，从这里开始分段即可。</summary>
    static int HardLineStart(string s, int offset)
    {
        while (offset > 0 && !(IsNewLine(s[offset - 1]) && !(s[offset - 1] == '\r' && offset < s.Length && s[offset] == '\n'))) offset--;
        return offset;
    }

    /// <summary>向前到下一个词尾：跳过空白与换行，再跳过一个词或一串标点。</summary>
    public static int NextWordEnd(string s, int offset)
    {
        int i = Snap(s, offset);
        var runs = new WordRuns(s.AsSpan(), HardLineStart(s, i));
        while (runs.MoveNext())
            if (runs.End > i && runs.Class is WordClass.Word or WordClass.Punct) return runs.End;
        return s.Length;
    }

    /// <summary>向后到上一个词首：跳过空白与换行，再跳过一个词或一串标点。</summary>
    public static int PreviousWordStart(string s, int offset)
    {
        int i = Snap(s, offset);
        while (i > 0)
        {
            // 从 i 前一个字符所在的行开始找；整行都是空白时继续看上一行
            int line = HardLineStart(s, i - 1);
            int result = -1;
            var runs = new WordRuns(s.AsSpan(), line);
            while (runs.MoveNext() && runs.Start < i)
                if (runs.Class is WordClass.Word or WordClass.Punct) result = runs.Start;
            if (result >= 0) return result;
            i = line;
        }
        return 0;
    }

    /// <summary>包含 <paramref name="offset"/> 的词（双击选词）；在空白或标点上时选中这一串空白或标点。</summary>
    public static (int Start, int End) WordAt(string s, int offset)
    {
        if (s.Length == 0) return (0, 0);
        int i = Snap(s, offset);
        if (i >= s.Length) i = PreviousGrapheme(s, s.Length);
        var runs = new WordRuns(s.AsSpan(), HardLineStart(s, i));
        while (runs.MoveNext())
            if (runs.End > i) return (runs.Start, runs.End);
        return (i, s.Length);
    }

    /// <summary>
    /// 单行输入框的值清洗（与 HTML 的 value sanitization 一致去掉换行；另去掉 Tab 以外的 C0 控制字符与 DEL、孤立代理）。
    /// </summary>
    public static string SanitizeSingleLine(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        int i = 0;
        while (i < text.Length && !Drop(text, i)) i++;
        if (i == text.Length) return text;
        var sb = new StringBuilder(text.Length);
        sb.Append(text, 0, i);
        for (; i < text.Length; i++)
            if (!Drop(text, i)) sb.Append(text[i]);
        return sb.ToString();
    }

    public static string SanitizeMultiline(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        int index = 0;
        while (index < text.Length && (text[index] == '\n' || !Drop(text, index))) index++;
        if (index == text.Length) return text;
        var result = new StringBuilder(text.Length);
        result.Append(text, 0, index);
        for (; index < text.Length; index++)
        {
            char c = text[index];
            if (c == '\r')
            {
                if (index + 1 < text.Length && text[index + 1] == '\n') index++;
                result.Append('\n');
            }
            else if (c == '\n' || !Drop(text, index)) result.Append(c);
        }
        return result.ToString();
    }

    static bool Drop(string s, int i)
    {
        char c = s[i];
        if (c < 0x20) return c != '\t';
        if (c == 0x7F) return true;
        if (char.IsHighSurrogate(c)) return i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1]);
        if (char.IsLowSurrogate(c)) return i == 0 || !char.IsHighSurrogate(s[i - 1]);
        return false;
    }

    public const char PasswordBullet = '•';

    /// <summary>密码掩码：每个字素簇一个圆点，与光标的移动单位一致。</summary>
    public static string Mask(string s) => new(PasswordBullet, ToDisplay(s, s.Length, password: true));

    /// <summary>文档下标 → 显示文本下标（密码框按字素簇计数，簇中间的下标算在簇首；否则相同）。</summary>
    public static int ToDisplay(string document, int offset, bool password)
    {
        offset = Snap(document, offset);
        if (!password) return offset;
        int n = 0;
        foreach (var g in TextSegmenter.EnumerateGraphemes(document.AsSpan()))
        {
            if (g.End > offset) break;
            n++;
        }
        return n;
    }

    /// <summary>显示文本下标 → 文档下标。</summary>
    public static int FromDisplay(string document, int displayOffset, bool password)
    {
        if (!password) return Snap(document, displayOffset);
        if (displayOffset <= 0) return 0;
        int n = 0;
        foreach (var g in TextSegmenter.EnumerateGraphemes(document.AsSpan()))
            if (++n == displayOffset) return g.End;
        return document.Length;
    }
}
