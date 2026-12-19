using System;
using System.Collections.Generic;
using AwAUI.Linux.Shared;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// AT-SPI Text 的码位偏移与边界查询（GetTextAt/Before/AfterOffset、GetStringAtOffset）：
/// 语义对照 atk_text_get_text_at_offset / atk_text_get_string_at_offset，偏移全部是码位。
/// </summary>
public class LinuxAtSpiTextTests
{
    const uint Char = LinuxAtSpiTextBoundary.Char;
    const uint WordStart = LinuxAtSpiTextBoundary.WordStart;
    const uint WordEnd = LinuxAtSpiTextBoundary.WordEnd;
    const uint SentenceStart = LinuxAtSpiTextBoundary.SentenceStart;
    const uint SentenceEnd = LinuxAtSpiTextBoundary.SentenceEnd;
    const uint LineStart = LinuxAtSpiTextBoundary.LineStart;
    const uint LineEnd = LinuxAtSpiTextBoundary.LineEnd;

    static (string, int, int) At(string text, int offset, uint boundary) => Tuple(LinuxAtSpiText.TextAtOffset(text, offset, boundary));

    static (string, int, int) Before(string text, int offset, uint boundary) => Tuple(LinuxAtSpiText.TextBeforeOffset(text, offset, boundary));

    static (string, int, int) After(string text, int offset, uint boundary) => Tuple(LinuxAtSpiText.TextAfterOffset(text, offset, boundary));

    static (string, int, int) StringAt(string text, int offset, uint granularity) => Tuple(LinuxAtSpiText.StringAtOffset(text, offset, granularity));

    static (string, int, int) Tuple(LinuxAtSpiTextRange r) => (r.Text, r.Start, r.End);

    // ---------------------------------------------------------------- 偏移换算

    [Fact]
    public void Offsets_convert_between_code_points_and_utf16()
    {
        const string text = "a\U0001F600b"; // 3 个字符，4 个 UTF-16 码元
        Assert.Equal(3, LinuxAtSpiText.Length(text));
        Assert.Equal(0, LinuxAtSpiText.Length(""));
        Assert.Equal(0, LinuxAtSpiText.Length(null));
        Assert.Equal(new[] { 0, 0, 1, 3, 4, 4 }, new[] { -1, 0, 1, 2, 3, 9 }.Select(o => LinuxAtSpiText.ToUtf16(text, o)));
        // 落在代理对中间（下标 2）时取该对的起点
        Assert.Equal(new[] { 0, 0, 1, 1, 2, 3, 3 }, new[] { -1, 0, 1, 2, 3, 4, 9 }.Select(i => LinuxAtSpiText.ToCodePoints(text, i)));

        // 孤立代理按一个字符计
        Assert.Equal(3, LinuxAtSpiText.Length("a\uD800b"));
        Assert.Equal(2, LinuxAtSpiText.ToUtf16("a\uD800b", 2));
        Assert.Equal(0xD800, LinuxAtSpiText.CharacterAt("a\uD800b", 1));
    }

    [Fact]
    public void Slice_and_character_at_use_code_points()
    {
        const string text = "x\U0001F600y\U0001F389";
        Assert.Equal("\U0001F600y", LinuxAtSpiText.Slice(text, 1, 3));
        Assert.Equal("y\U0001F389", LinuxAtSpiText.Slice(text, 2, -1));
        Assert.Equal(text, LinuxAtSpiText.Slice(text, -3, 99));
        Assert.Equal("", LinuxAtSpiText.Slice(text, 3, 1));
        Assert.Equal("", LinuxAtSpiText.Slice("", 0, -1));
        Assert.Equal(0x1F389, LinuxAtSpiText.CharacterAt(text, 3));
        Assert.Equal(-1, LinuxAtSpiText.CharacterAt(text, 4));
        Assert.Equal(-1, LinuxAtSpiText.CharacterAt(text, -1));
    }

    // ---------------------------------------------------------------- CHAR

    [Fact]
    public void Char_boundary_returns_one_character()
    {
        const string text = "abc";
        Assert.Equal(("a", 0, 1), At(text, 0, Char));
        Assert.Equal(("c", 2, 3), At(text, 2, Char));
        Assert.Equal(("", 3, 3), At(text, 3, Char));      // 文本末尾没有字符
        Assert.Equal(("", 0, 0), Before(text, 0, Char));
        Assert.Equal(("a", 0, 1), Before(text, 1, Char));
        Assert.Equal(("c", 2, 3), Before(text, 3, Char));
        Assert.Equal(("b", 1, 2), After(text, 0, Char));
        Assert.Equal(("", 3, 3), After(text, 2, Char));
        Assert.Equal(("", 3, 3), After(text, 3, Char));
    }

    [Fact]
    public void Char_boundary_keeps_combining_marks_and_emoji_sequences_together()
    {
        // e + U+0301、x、U+1F468 ZWJ U+1F469（emoji ZWJ 序列）、y：7 个码位，4 个字素簇
        const string text = "e\u0301x\U0001F468\u200D\U0001F469y";
        const string family = "\U0001F468\u200D\U0001F469";
        Assert.Equal(7, LinuxAtSpiText.Length(text));
        Assert.Equal(("e\u0301", 0, 2), At(text, 0, Char));
        Assert.Equal(("e\u0301", 0, 2), At(text, 1, Char)); // 偏移落在簇中间：返回整个簇
        Assert.Equal(("x", 2, 3), After(text, 0, Char));
        Assert.Equal((family, 3, 6), At(text, 4, Char));
        Assert.Equal((family, 3, 6), After(text, 2, Char));
        Assert.Equal((family, 3, 6), Before(text, 6, Char));
        Assert.Equal(("y", 6, 7), After(text, 5, Char));
        Assert.Equal(0x1F468, LinuxAtSpiText.CharacterAt(text, 3));
        Assert.Equal(0x200D, LinuxAtSpiText.CharacterAt(text, 4));
    }

    // ---------------------------------------------------------------- WORD

    [Fact]
    public void Word_start_runs_from_a_word_to_the_next_word()
    {
        // 单词 Hello[0,5)、world[7,12)、foo[15,18)；标点与（多个）空白归入前一个单位
        const string text = "Hello, world!  foo";
        Assert.Equal(("Hello, ", 0, 7), At(text, 0, WordStart));
        Assert.Equal(("Hello, ", 0, 7), At(text, 6, WordStart));
        Assert.Equal(("world!  ", 7, 15), At(text, 7, WordStart));
        Assert.Equal(("world!  ", 7, 15), At(text, 14, WordStart));
        Assert.Equal(("foo", 15, 18), At(text, 15, WordStart));
        Assert.Equal(("foo", 15, 18), At(text, 18, WordStart)); // 末尾：最后一个单位

        Assert.Equal(("", 0, 0), Before(text, 3, WordStart));
        Assert.Equal(("Hello, ", 0, 7), Before(text, 7, WordStart));
        Assert.Equal(("world!  ", 7, 15), Before(text, 18, WordStart));
        Assert.Equal(("world!  ", 7, 15), After(text, 0, WordStart));
        Assert.Equal(("foo", 15, 18), After(text, 7, WordStart));
        Assert.Equal(("", 18, 18), After(text, 15, WordStart));
    }

    [Fact]
    public void Word_end_runs_from_the_previous_word_end_to_this_word_end()
    {
        const string text = "Hello, world!  foo";
        Assert.Equal(("Hello", 0, 5), At(text, 0, WordEnd));
        Assert.Equal(("Hello", 0, 5), At(text, 4, WordEnd));
        Assert.Equal((", world", 5, 12), At(text, 5, WordEnd));
        Assert.Equal(("!  foo", 12, 18), At(text, 12, WordEnd));
        Assert.Equal(("!  foo", 12, 18), At(text, 18, WordEnd));
        Assert.Equal(("Hello", 0, 5), Before(text, 5, WordEnd));
        Assert.Equal((", world", 5, 12), After(text, 0, WordEnd));
        Assert.Equal(("", 18, 18), After(text, 12, WordEnd));
    }

    [Fact]
    public void Leading_whitespace_and_whitespace_only_text_form_their_own_unit()
    {
        const string text = "  foo bar";
        Assert.Equal(("  ", 0, 2), At(text, 0, WordStart));
        Assert.Equal(("  ", 0, 2), At(text, 1, WordStart));
        Assert.Equal(("foo ", 2, 6), At(text, 2, WordStart));
        Assert.Equal(("  foo", 0, 5), At(text, 0, WordEnd));
        Assert.Equal((" bar", 5, 9), At(text, 5, WordEnd));

        Assert.Equal(("   ", 0, 3), At("   ", 1, WordStart));
        Assert.Equal(("   ", 0, 3), At("   ", 1, WordEnd));
        Assert.Equal(("", 1, 1), StringAt("   ", 1, LinuxAtSpiTextGranularity.Word));
    }

    [Fact]
    public void Words_with_combining_marks_apostrophes_and_numbers_stay_whole()
    {
        const string text = "cafe\u0301 can't 3.14";
        Assert.Equal(("cafe\u0301", 0, 5), At(text, 0, WordEnd));
        Assert.Equal(("cafe\u0301 ", 0, 6), At(text, 4, WordStart));
        Assert.Equal(("can't ", 6, 12), At(text, 8, WordStart));
        Assert.Equal(("3.14", 12, 16), At(text, 14, WordStart));
    }

    [Fact]
    public void Cjk_ideographs_are_words_of_one_character()
    {
        // 没有词典断词：每个表意文字各是一个单词，全角标点归入前一个单位
        const string text = "你好，世界。";
        Assert.Equal(("你", 0, 1), At(text, 0, WordStart));
        Assert.Equal(("好，", 1, 3), At(text, 1, WordStart));
        Assert.Equal(("好，", 1, 3), At(text, 2, WordStart));
        Assert.Equal(("世", 3, 4), After(text, 2, WordStart));
        Assert.Equal(("界。", 4, 6), At(text, 4, WordStart));
        Assert.Equal(("，世", 2, 4), At(text, 2, WordEnd));
        Assert.Equal(("好", 1, 2), StringAt(text, 2, LinuxAtSpiTextGranularity.Word));
    }

    [Fact]
    public void Emoji_offsets_are_code_points()
    {
        // "hi \U0001F600 there"：10 个字符（UTF-16 为 11）；emoji 不是单词，归入前一个单位
        const string text = "hi \U0001F600 there";
        Assert.Equal(("hi \U0001F600 ", 0, 5), At(text, 3, WordStart));
        Assert.Equal(("there", 5, 10), At(text, 5, WordStart));
        Assert.Equal(("there", 5, 10), After(text, 0, WordStart));
        Assert.Equal((" \U0001F600 there", 2, 10), At(text, 3, WordEnd));
        Assert.Equal(("\U0001F600", 3, 4), At(text, 3, Char));
        Assert.Equal((" ", 4, 5), After(text, 3, Char));
        Assert.Equal(("there", 5, 10), StringAt(text, 10, LinuxAtSpiTextGranularity.Word));
    }

    // ---------------------------------------------------------------- SENTENCE

    [Fact]
    public void Sentence_start_and_end_boundaries()
    {
        // 句子：“Hi there. ”[0,10)、“How are you?  ”[10,24)、“Fine.”[24,29)
        const string text = "Hi there. How are you?  Fine.";
        Assert.Equal(("Hi there. ", 0, 10), At(text, 0, SentenceStart));
        Assert.Equal(("How are you?  ", 10, 24), At(text, 12, SentenceStart));
        Assert.Equal(("Fine.", 24, 29), At(text, 29, SentenceStart));
        Assert.Equal(("Hi there. ", 0, 10), Before(text, 12, SentenceStart));
        Assert.Equal(("Fine.", 24, 29), After(text, 12, SentenceStart));
        Assert.Equal(("", 29, 29), After(text, 25, SentenceStart));

        Assert.Equal(("Hi there.", 0, 9), At(text, 0, SentenceEnd));
        Assert.Equal((" How are you?", 9, 22), At(text, 9, SentenceEnd));
        Assert.Equal(("  Fine.", 22, 29), At(text, 22, SentenceEnd));
        Assert.Equal((" How are you?", 9, 22), Before(text, 22, SentenceEnd));
        Assert.Equal((" How are you?", 9, 22), After(text, 0, SentenceEnd));
    }

    [Fact]
    public void Sentence_string_excludes_trailing_whitespace_and_falls_back_to_the_previous_sentence()
    {
        const string text = "Hi there. How are you?  Fine.";
        const uint sentence = LinuxAtSpiTextGranularity.Sentence;
        Assert.Equal(("Hi there.", 0, 9), StringAt(text, 0, sentence));
        Assert.Equal(("Hi there.", 0, 9), StringAt(text, 9, sentence)); // 句末空白：前一个句子
        Assert.Equal(("How are you?", 10, 22), StringAt(text, 10, sentence));
        Assert.Equal(("How are you?", 10, 22), StringAt(text, 23, sentence));
        Assert.Equal(("Fine.", 24, 29), StringAt(text, 29, sentence));
    }

    [Fact]
    public void Cjk_sentences_split_after_ideographic_full_stop()
    {
        const string text = "你好。世界！";
        Assert.Equal(("你好。", 0, 3), At(text, 1, SentenceStart));
        Assert.Equal(("世界！", 3, 6), After(text, 1, SentenceStart));
        Assert.Equal(("世界！", 3, 6), StringAt(text, 4, LinuxAtSpiTextGranularity.Sentence));
    }

    // ---------------------------------------------------------------- LINE / PARAGRAPH

    [Fact]
    public void Line_boundaries_follow_hard_line_breaks()
    {
        // 行：one\n[0,4)、two\r\n[4,9)、three U+2028 [9,15)、four[15,19)
        const string text = "one\ntwo\r\nthree\u2028four";
        Assert.Equal(("one\n", 0, 4), At(text, 0, LineStart));
        Assert.Equal(("one\n", 0, 4), At(text, 3, LineStart));   // 换行符属于它所结束的那一行
        Assert.Equal(("two\r\n", 4, 9), At(text, 5, LineStart));
        Assert.Equal(("two\r\n", 4, 9), At(text, 8, LineStart)); // CRLF 不拆开
        Assert.Equal(("three\u2028", 9, 15), At(text, 10, LineStart));
        Assert.Equal(("four", 15, 19), At(text, 19, LineStart));
        Assert.Equal(("", 0, 0), Before(text, 2, LineStart));
        Assert.Equal(("one\n", 0, 4), Before(text, 5, LineStart));
        Assert.Equal(("three\u2028", 9, 15), After(text, 5, LineStart));
        Assert.Equal(("", 19, 19), After(text, 15, LineStart));

        Assert.Equal(("one", 0, 3), At(text, 0, LineEnd));
        Assert.Equal(("\ntwo", 3, 7), At(text, 3, LineEnd));
        Assert.Equal(("\r\nthree", 7, 14), At(text, 8, LineEnd));
        Assert.Equal(("\u2028four", 14, 19), At(text, 14, LineEnd));
        Assert.Equal(("\ntwo", 3, 7), Before(text, 7, LineEnd));
        Assert.Equal(("\ntwo", 3, 7), After(text, 0, LineEnd));
    }

    [Fact]
    public void Trailing_line_break_leaves_an_empty_last_line()
    {
        const string text = "abc\n";
        Assert.Equal(("abc\n", 0, 4), At(text, 0, LineStart));
        Assert.Equal(("", 4, 4), At(text, 4, LineStart));
        Assert.Equal(("abc\n", 0, 4), Before(text, 4, LineStart));
        Assert.Equal(("", 4, 4), After(text, 0, LineStart));
        Assert.Equal(("abc", 0, 3), At(text, 0, LineEnd));
        Assert.Equal(("\n", 3, 4), At(text, 4, LineEnd));

        Assert.Equal(("abc", 0, 3), StringAt(text, 3, LinuxAtSpiTextGranularity.Line));
        Assert.Equal(("", 4, 4), StringAt(text, 4, LinuxAtSpiTextGranularity.Line));
    }

    [Fact]
    public void Line_and_paragraph_strings_exclude_the_separator()
    {
        const string text = "one\ntwo\r\nthree\u2028four";
        const uint line = LinuxAtSpiTextGranularity.Line;
        const uint paragraph = LinuxAtSpiTextGranularity.Paragraph;
        Assert.Equal(("one", 0, 3), StringAt(text, 0, line));
        Assert.Equal(("one", 0, 3), StringAt(text, 3, line));
        Assert.Equal(("two", 4, 7), StringAt(text, 8, line));
        Assert.Equal(("three", 9, 14), StringAt(text, 14, line));
        Assert.Equal(("four", 15, 19), StringAt(text, 19, line));

        // U+2028 只分行、不分段
        Assert.Equal(("one", 0, 3), StringAt(text, 3, paragraph));
        Assert.Equal(("three\u2028four", 9, 19), StringAt(text, 10, paragraph));
        Assert.Equal(("three\u2028four", 9, 19), StringAt(text, 19, paragraph));
        Assert.Equal(("b", 2, 3), StringAt("a\u2029b", 2, paragraph));
    }

    // ---------------------------------------------------------------- GetStringAtOffset

    [Fact]
    public void String_at_offset_char_and_word()
    {
        const uint ch = LinuxAtSpiTextGranularity.Char;
        const uint word = LinuxAtSpiTextGranularity.Word;
        Assert.Equal(("e\u0301", 0, 2), StringAt("e\u0301x", 1, ch));
        Assert.Equal(("x", 2, 3), StringAt("e\u0301x", 2, ch));
        Assert.Equal(("", 3, 3), StringAt("e\u0301x", 3, ch));

        const string text = "Hello, world!  foo";
        Assert.Equal(("Hello", 0, 5), StringAt(text, 0, word));
        Assert.Equal(("Hello", 0, 5), StringAt(text, 3, word));
        Assert.Equal(("Hello", 0, 5), StringAt(text, 5, word)); // 不在单词内：前一个单词
        Assert.Equal(("Hello", 0, 5), StringAt(text, 6, word));
        Assert.Equal(("world", 7, 12), StringAt(text, 7, word));
        Assert.Equal(("world", 7, 12), StringAt(text, 14, word));
        Assert.Equal(("foo", 15, 18), StringAt(text, 18, word));
        Assert.Equal(("", 0, 0), StringAt("  foo", 0, word));      // 前面没有单词
    }

    // ---------------------------------------------------------------- 越界与不变量

    [Fact]
    public void Out_of_range_offsets_empty_text_and_unknown_types_return_empty()
    {
        foreach (uint boundary in new[] { Char, WordStart, LineEnd })
        {
            Assert.Equal(("", 0, 0), At("abc", -1, boundary));
            Assert.Equal(("", 0, 0), At("abc", 4, boundary));
            Assert.Equal(("", 0, 0), Before("abc", 4, boundary));
            Assert.Equal(("", 0, 0), After("abc", -1, boundary));
            Assert.Equal(("", 0, 0), At("", 0, boundary));
            Assert.Equal(("", 0, 0), Before("", 0, boundary));
            Assert.Equal(("", 0, 0), After("", 0, boundary));
        }
        Assert.Equal(("", 0, 0), At("abc", 0, 7));
        Assert.Equal(("", 0, 0), StringAt("abc", 4, LinuxAtSpiTextGranularity.Char));
        Assert.Equal(("", 0, 0), StringAt("abc", 0, 9));
        Assert.Equal(("", 0, 0), StringAt("", 0, LinuxAtSpiTextGranularity.Line));
        // "\U0001F600" 只有 1 个字符：码位偏移 2 越界（尽管 UTF-16 长度是 2）
        Assert.Equal(("", 0, 0), At("\U0001F600", 2, Char));
        Assert.Equal(("", 1, 1), At("\U0001F600", 1, Char));
    }

    [Theory]
    [InlineData("Hi \U0001F600 you.\nNext \U0001F468\u200D\U0001F469 line?  e\u0301 \U0001F1E8\U0001F1F3 end\r\n")]
    [InlineData("\U0001F600\U0001F601\U0001F602")]
    [InlineData("你好，世界。\u2028第二行")]
    [InlineData("a\uD800b\uDC00c")]
    public void Every_boundary_partitions_the_text_without_splitting_surrogate_pairs(string text)
    {
        int length = LinuxAtSpiText.Length(text);
        foreach (uint boundary in new[] { Char, WordStart, WordEnd, SentenceStart, SentenceEnd, LineStart, LineEnd })
        {
            // 从开头起反复取“下一个单位”，应首尾相接地覆盖整段文本
            var pieces = new List<string>();
            var first = LinuxAtSpiText.TextAtOffset(text, 0, boundary);
            Assert.Equal(0, first.Start);
            for (var r = first; r.End > r.Start; r = LinuxAtSpiText.TextAfterOffset(text, r.Start, boundary))
            {
                AssertWellFormed(text, r);
                pieces.Add(r.Text);
                Assert.True(pieces.Count <= length, "after-offset must make progress");
            }
            Assert.Equal(text, string.Concat(pieces));

            for (int offset = 0; offset <= length; offset++)
            {
                var at = LinuxAtSpiText.TextAtOffset(text, offset, boundary);
                AssertWellFormed(text, at);
                Assert.True(at.Start <= offset && (offset < at.End || offset == length), $"{boundary}@{offset}: {at}");
                AssertWellFormed(text, LinuxAtSpiText.TextBeforeOffset(text, offset, boundary));
                AssertWellFormed(text, LinuxAtSpiText.TextAfterOffset(text, offset, boundary));
            }
        }
        for (uint granularity = LinuxAtSpiTextGranularity.Char; granularity <= LinuxAtSpiTextGranularity.Paragraph; granularity++)
            for (int offset = 0; offset <= length; offset++)
                AssertWellFormed(text, LinuxAtSpiText.StringAtOffset(text, offset, granularity));
    }

    static void AssertWellFormed(string text, LinuxAtSpiTextRange range)
    {
        Assert.True(range.Start <= range.End, range.ToString());
        Assert.Equal(LinuxAtSpiText.Slice(text, range.Start, range.End), range.Text);
        Assert.Equal(range.End - range.Start, LinuxAtSpiText.Length(range.Text));
        if (range.Text.Length > 0)
        {
            // 代理对不被拆开：单位不以低代理开头（除非原文本身是孤立代理），也不以高代理结尾
            int start = LinuxAtSpiText.ToUtf16(text, range.Start);
            int end = LinuxAtSpiText.ToUtf16(text, range.End);
            Assert.False(start > 0 && char.IsHighSurrogate(text[start - 1]) && char.IsLowSurrogate(text[start]));
            Assert.False(end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]));
        }
    }
}
