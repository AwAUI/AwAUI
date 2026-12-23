using System.Text;
using AwAUI.Graphics;
using AwAUI.Text.OpenType;
using AwAUI.Unicode;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>双向布局的边角情形：'rtlm' 镜像形式、UAX #9 L1 的行尾重置、省略号截断处的重新整形。</summary>
public class BidiEdgeCaseTests
{
    const string Beh = "ب";
    const ParagraphDirection Rtl = ParagraphDirection.RightToLeft;

    static OpenTypeFace Font => OpenTypeShaperTests.Face("AwATest-Layout.ttf");

    static DefaultTextEngine CreateEngine()
    {
        var fonts = new FontCollection();
        fonts.Register(Font);
        return new DefaultTextEngine(fonts, defaultFontFamilies: new[] { Font.Descriptor.FamilyName });
    }

    static ParagraphStyle Para(ParagraphDirection dir, string? ellipsis = null, OverflowWrap wrap = OverflowWrap.Normal, int maxLines = 0, WhiteSpace ws = WhiteSpace.Normal) =>
        P(ws, style: Ts(1000), dir: dir, ellipsis: ellipsis, overflowWrap: wrap, maxLines: maxLines);

    static ushort[] Ids(TextLayout l) => Record(l).Glyphs.SelectMany(g => g.Run.Glyphs.ToArray()).ToArray();

    // ---------------------------------------------------------------- 镜像

    /// <summary>测试字体的 'salt'（a → a.alt1）改名为 'rtlm'，并把 '(' 与 ∑ 都映射到 a 的字形。</summary>
    static OpenTypeFace RtlmFont()
    {
        var tables = SyntheticFont.ReadTables(File.ReadAllBytes(Path.Combine(TestFonts.FontsDir, "AwATest-Layout.ttf")));
        byte[] gsub = tables["GSUB"], salt = Encoding.ASCII.GetBytes("salt");
        int renamed = 0;
        for (int at; (at = gsub.AsSpan().IndexOf(salt)) >= 0; renamed++) Encoding.ASCII.GetBytes("rtlm").CopyTo(gsub, at);
        Assert.True(renamed > 0);
        Assert.True(Font.TryGetGlyph('a', out var a));
        tables["cmap"] = SyntheticFont.CmapFormat4(('(', a), ('a', a), (0x2211, a));
        return OpenTypeFace.Load(SyntheticFont.Assemble(tables));
    }

    [Fact]
    public void Rtlm_applies_to_rtl_characters_without_a_unicode_mirror()
    {
        var face = RtlmFont();
        Assert.True(face.TryGetGlyph('a', out var plain));
        ushort Shape(string text, bool rtl) =>
            Assert.Single(OpenTypeShaper.Instance.Shape(new ShapeRequest(text, face, 1000) { RightToLeft = rtl, Script = Script.Latin }).Glyphs.ToArray());

        Assert.Equal(plain, Shape("∑", rtl: false));
        Assert.NotEqual(plain, Shape("∑", rtl: true));
        // 有 Bidi_Mirroring_Glyph 的字符已由布局换成镜像字符，不能再镜像一次
        Assert.Equal(plain, Shape("(", rtl: true));
    }

    [Fact]
    public void Mirrored_pairs_outside_the_bmp_are_swapped_in_rtl_text()
    {
        // U+1DB03 / U+1DB04 是非 BMP 中的镜像对（代理对）
        const int left = 0x1DB03, right = 0x1DB04;
        Assert.Equal(right, UnicodeData.GetBidiMirroringGlyph(left));
        var shaper = new RecordingShaper();
        var fonts = new FontCollection();
        fonts.Register(Font);
        var engine = new DefaultTextEngine(fonts, shaper, defaultFontFamilies: new[] { Font.Descriptor.FamilyName });
        string text = "ב" + char.ConvertFromUtf32(left) + "ב";
        Lay(text, Para(Rtl), engine: engine);
        string shaped = string.Concat(shaper.Texts);
        Assert.Contains(char.ConvertFromUtf32(right), shaped);
        Assert.DoesNotContain(char.ConvertFromUtf32(left), shaped);

        shaper.Texts.Clear();
        Lay("a" + char.ConvertFromUtf32(left) + "a", Para(ParagraphDirection.LeftToRight), engine: engine);
        Assert.DoesNotContain(char.ConvertFromUtf32(right), string.Concat(shaper.Texts));
    }

    [Fact]
    public void A_mirror_of_a_different_utf16_length_is_substituted_by_the_shaper()
    {
        // ∝（U+221D）与 U+1DB10 互为镜像，长度不同：不能改写文本，整形器查字形时替换；字体没有镜像字形时保持原字形
        Assert.True(Font.TryGetGlyph('a', out var a));
        Assert.True(Font.TryGetGlyph('b', out var b));
        ushort Shape(OpenTypeFace face, bool rtl)
        {
            var run = OpenTypeShaper.Instance.Shape(new ShapeRequest("∝", face, 1000) { RightToLeft = rtl, Script = Script.Latin });
            Assert.Equal(0, Assert.Single(run.Clusters.ToArray()));
            return Assert.Single(run.Glyphs.ToArray());
        }

        var both = WithCmap(CmapFormat12((0x221D, a), (0x1DB10, b)));
        Assert.Equal(a, Shape(both, rtl: false));
        Assert.Equal(b, Shape(both, rtl: true));
        Assert.Equal(a, Shape(WithCmap(CmapFormat12((0x221D, a))), rtl: true));
    }

    static OpenTypeFace WithCmap(byte[] cmap)
    {
        var tables = SyntheticFont.ReadTables(File.ReadAllBytes(Path.Combine(TestFonts.FontsDir, "AwATest-Layout.ttf")));
        tables["cmap"] = cmap;
        return OpenTypeFace.Load(SyntheticFont.Assemble(tables));
    }

    static byte[] CmapFormat12(params (int Cp, int Glyph)[] map)
    {
        var w = new BeWriter();
        w.U16(12).U16(0).U32((uint)(16 + 12 * map.Length)).U32(0).U32((uint)map.Length);
        foreach (var (cp, glyph) in map) w.U32((uint)cp).U32((uint)cp).U32((uint)glyph);
        return SyntheticFont.CmapWith((3, 10, w.ToArray()));
    }

    sealed class RecordingShaper : TextShaper
    {
        public List<string> Texts { get; } = new();

        public override ShapedRun Shape(in ShapeRequest request)
        {
            Texts.Add(request.Text.Slice(request.Range.Min, request.Range.Length).ToString());
            return OpenTypeShaper.Instance.Shape(request);
        }
    }

    // ---------------------------------------------------------------- L1

    [Fact]
    public void Trailing_space_before_an_isolate_terminator_hangs_at_the_line_end()
    {
        // RLI א ב 空格 PDI：空格的嵌入层级为 1，不重置就会排到希伯来文的左边，把文字推开
        const string text = "\u2067אב \u2069";
        var with = Lay(text);
        var without = Lay("\u2067אב\u2069");
        Assert.Equal(without.Width, with.Width, 2);
        Assert.Equal(without.GetCaretRect(new TextPosition(1)).X, with.GetCaretRect(new TextPosition(1)).X, 2);
        Assert.Equal(without.Width, with.GetCaretRect(new TextPosition(3)).X, 2);
    }

    [Fact]
    public void Preserved_trailing_spaces_take_the_paragraph_level()
    {
        // white-space: pre 的行尾空白不悬挂（计入行宽），但 L1 照样要求它们取段落层级，排在行的末端
        const string text = "\u2067אב \u2069";
        var l = Lay(text, P(WhiteSpace.Pre));
        float space = Lay("a b").Width - Lay("ab").Width;
        Assert.Equal(l.Width - space, l.GetCaretRect(new TextPosition(1)).X, 2);
    }

    [Fact]
    public void Spaces_before_a_tab_take_the_paragraph_level()
    {
        // L1 第 3 条：制表符之前的空白也取段落层级。RLI א 空格 制表符 ב PDI
        var l = Lay("\u2067א \tב\u2069", P(WhiteSpace.Pre));
        Assert.Equal(0, l.GetCaretRect(new TextPosition(2)).X - GlyphRight(l, 1), 2);

        static float GlyphRight(TextLayout l, int offset)
        {
            var rects = new List<Rect>();
            l.GetSelectionRects(new TextRange(offset, offset + 1), rects);
            return Assert.Single(rects).Right;
        }
    }

    // ---------------------------------------------------------------- 截断

    [Fact]
    public void Truncated_arabic_word_ends_in_a_final_form()
    {
        // "ببببب…" 截断后与单独的较短的词字形相同：最后一个字母是尾部形式，不是中间形式
        var engine = CreateEngine();
        string word = string.Concat(Enumerable.Repeat(Beh, 6));
        var full = Lay(word, Para(Rtl), engine: engine);
        var l = Lay(word, Para(Rtl, ellipsis: "a"), full.Width * 0.7f, engine);
        Assert.True(Font.TryGetGlyph('a', out var ellipsis));
        var ids = Ids(l);
        Assert.Contains(ellipsis, ids);
        int kept = ids.Length - 1;
        Assert.InRange(kept, 2, 5);
        Assert.Equal(Ids(Lay(word[..kept], Para(Rtl), engine: engine)), ids.Where(g => g != ellipsis));
        Assert.True(l.Width <= full.Width * 0.7f + 0.01f);
        Assert.Equal(Lay(word[..kept], Para(Rtl), engine: engine).Width + Font.GetAdvance(ellipsis), l.Width, 1);
    }

    [Fact]
    public void Truncating_inside_a_ligature_reshapes_the_kept_letters()
    {
        // 放得下 "ff" 与省略号、放不下 "ffi"：保留的部分按 "ff" 单独整形，不画整个 ffi 字形，也不整组丢掉
        var engine = CreateEngine();
        var ff = Lay("ff", Para(ParagraphDirection.LeftToRight), engine: engine);
        Assert.True(Font.TryGetGlyph('a', out var a));
        float width = ff.Width + Font.GetAdvance(a) + 1;
        var l = Lay("ffiffi", Para(ParagraphDirection.LeftToRight, ellipsis: "a"), width, engine);
        var ids = Ids(l);
        Assert.Equal(a, ids[^1]);
        var lig = Ids(Lay("ffi", Para(ParagraphDirection.LeftToRight), engine: engine))[0];
        if (ids.Contains(lig)) Assert.Equal(Font.GetAdvance(lig) + Font.GetAdvance(a), l.Width, 1);
        else Assert.Equal(Ids(ff), ids[..^1]);
        Assert.True(l.Width <= width + 0.01f);
        // 每个保留的字形的前进量之和等于行宽：字形与宽度相符
        Assert.Equal(ids.Sum(g => Font.GetAdvance(g)), l.Width, 1);
    }

    [Fact]
    public void Relayout_and_derived_layouts_do_not_keep_the_reshaped_cut()
    {
        var engine = CreateEngine();
        string word = string.Concat(Enumerable.Repeat(Beh, 6));
        var fresh = Lay(word, Para(Rtl, ellipsis: "a"), engine: engine);
        float full = fresh.Width;
        var expected = Ids(fresh);
        var l = Lay(word, Para(Rtl, ellipsis: "a"), full * 0.7f, engine);
        var truncated = Ids(l);
        Assert.NotEqual(expected, truncated);

        // 换色得到的布局共享整形结果：必须是未截断的
        var red = new TextStyle { FontSize = 1000, Color = Color.FromRgb(255, 0, 0) };
        var b = engine.CreateParagraphBuilder(P(style: red, dir: Rtl, ellipsis: "a"));
        b.AddText(word);
        var recolored = b.Build(l);
        recolored.Layout(float.PositiveInfinity);
        Assert.Equal(expected, Ids(recolored));

        l.Layout(float.PositiveInfinity);
        Assert.Equal(expected, Ids(l));
        Assert.Equal(full, l.Width, 2);
        l.Layout(full * 0.7f);
        Assert.Equal(truncated, Ids(l));
        for (float w = 0; w <= full; w += full / 40)
        {
            l.Layout(w);
            Assert.Equal(Ids(Lay(word, Para(Rtl, ellipsis: "a"), w, engine)), Ids(l));
        }
    }

    [Fact]
    public void Max_lines_truncation_of_a_wrapped_arabic_word_reshapes_only_the_last_line()
    {
        var engine = CreateEngine();
        string word = string.Concat(Enumerable.Repeat(Beh, 9));
        float w = Lay(word, Para(Rtl), engine: engine).Width / 3;
        var wrapped = Lay(word, Para(Rtl, wrap: OverflowWrap.Anywhere), w, engine);
        var l = Lay(word, Para(Rtl, "a", OverflowWrap.Anywhere, maxLines: 2), w, engine);
        Assert.Equal(2, l.LineCount);
        Assert.True(l.DidExceedMaxLines);
        // 第一行没有截断：字形与不限行数时相同（词内换行保持连写形式）
        Assert.Equal(FirstLine(wrapped), FirstLine(l));
        Assert.Equal(wrapped.MinIntrinsicWidth, l.MinIntrinsicWidth, 2);
        Assert.All(Enumerable.Range(0, 2), i => Assert.True(l.GetLine(i).Width <= w + 0.01f));

        static ushort[] FirstLine(TextLayout l)
        {
            float bottom = l.GetLine(0).Top + l.GetLine(0).Height;
            return Record(l).Glyphs.Where(g => g.Origin.Y < bottom).SelectMany(g => g.Run.Glyphs.ToArray()).ToArray();
        }
    }
}
