using System.Buffers.Binary;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Text.OpenType;
using static AwAUI.Text.UnitTests.Layout.Kit;

namespace AwAUI.Text.UnitTests.Layout;

/// <summary>连字内部的插入点（GDEF LigCaretList）与切开连字的操作：省略号截断、紧急断行、分段绘制与区间遮罩。</summary>
public class LigatureSplitTests
{
    const string LamAlef = "لا";

    static readonly byte[] s_font = File.ReadAllBytes(Path.Combine(TestFonts.FontsDir, "AwATest-Layout.ttf"));

    static OpenTypeFace Plain => OpenTypeShaperTests.Face("AwATest-Layout.ttf");

    static DefaultTextEngine EngineOf(OpenTypeFace face)
    {
        var fonts = new FontCollection();
        fonts.Register(face);
        return new DefaultTextEngine(fonts, defaultFontFamilies: new[] { face.Descriptor.FamilyName });
    }

    static ParagraphStyle Para(ParagraphDirection dir = ParagraphDirection.LeftToRight, OverflowWrap wrap = OverflowWrap.Normal,
        string? ellipsis = null, TextStyle? style = null) =>
        P(style: style ?? Ts(1000), dir: dir, overflowWrap: wrap, ellipsis: ellipsis);

    static ushort LigatureGlyph(string text, ParagraphDirection dir) =>
        Record(EngineOf(Plain).CreateLayout(text, Para(dir))).Glyphs.Single().Run.Glyphs[0];

    /// <summary>在测试字体的 GDEF 末尾追加 LigCaretList（只覆盖 <paramref name="glyph"/>）。</summary>
    static OpenTypeFace WithCarets(ushort glyph, int format, params short[] carets)
    {
        var tables = new Dictionary<string, byte[]>();
        int n = BinaryPrimitives.ReadUInt16BigEndian(s_font.AsSpan(4));
        for (int i = 0; i < n; i++)
        {
            var rec = s_font.AsSpan(12 + i * 16, 16);
            string tag = System.Text.Encoding.ASCII.GetString(rec[..4]);
            int offset = (int)BinaryPrimitives.ReadUInt32BigEndian(rec[8..]), length = (int)BinaryPrimitives.ReadUInt32BigEndian(rec[12..]);
            tables[tag] = s_font.AsSpan(offset, length).ToArray();
        }
        var gdef = tables["GDEF"].ToList();
        if (gdef.Count % 2 != 0) gdef.Add(0);
        int list = gdef.Count;
        void U16(int v) { gdef.Add((byte)(v >> 8)); gdef.Add((byte)v); }
        U16(6); U16(1); U16(12);                       // LigCaretList：coverage、1 个字形、LigGlyph
        U16(1); U16(1); U16(glyph);                    // Coverage 格式 1
        int size = format == 3 ? 6 : 4;
        U16(carets.Length);                            // LigGlyph
        for (int i = 0; i < carets.Length; i++) U16(2 + carets.Length * 2 + i * size);
        foreach (short c in carets)
        {
            U16(format);
            U16(c);
            if (format == 3) U16(0);
        }
        var bytes = gdef.ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(8), (ushort)list);
        tables["GDEF"] = bytes;
        return OpenTypeFace.Load(SyntheticFont.Assemble(tables));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Carets_inside_a_ligature_come_from_the_font(int format)
    {
        var face = WithCarets(LigatureGlyph("ffi", ParagraphDirection.LeftToRight), format, 300, 600);
        var l = Lay("ffi", Para(), engine: EngineOf(face));
        Assert.Equal(760, l.Width, 1);
        Assert.Equal(300, l.GetCaretRect(new TextPosition(1)).X, 1);
        Assert.Equal(600, l.GetCaretRect(new TextPosition(2)).X, 1);
        Assert.Equal(1, l.HitTest(new Point(440, 10)).Offset);
        Assert.Equal(2, l.HitTest(new Point(460, 10)).Offset);
    }

    [Theory]
    [InlineData(new short[] { 300 })]             // 个数不符
    [InlineData(new short[] { 600, 300 })]        // 不递增
    [InlineData(new short[] { 300, 900 })]        // 超出前进量
    public void Unusable_carets_fall_back_to_an_even_split(short[] carets)
    {
        var face = WithCarets(LigatureGlyph("ffi", ParagraphDirection.LeftToRight), 1, carets);
        var l = Lay("ffi", Para(), engine: EngineOf(face));
        Assert.Equal(760f / 3, l.GetCaretRect(new TextPosition(1)).X, 1);
        Assert.Equal(760f * 2 / 3, l.GetCaretRect(new TextPosition(2)).X, 1);
    }

    [Fact]
    public void Contour_point_carets_are_not_supported_and_fall_back()
    {
        var face = WithCarets(LigatureGlyph("ffi", ParagraphDirection.LeftToRight), 2, 1, 2);
        Assert.Equal(760f / 3, Lay("ffi", Para(), engine: EngineOf(face)).GetCaretRect(new TextPosition(1)).X, 1);
    }

    [Fact]
    public void Rtl_ligature_carets_are_measured_from_the_left()
    {
        // 插入点坐标从字形左侧量起：lam（逻辑上在前）占右侧 560 − 200
        var face = WithCarets(LigatureGlyph(LamAlef, ParagraphDirection.RightToLeft), 1, 200);
        var l = Lay(LamAlef, Para(ParagraphDirection.RightToLeft), engine: EngineOf(face));
        Assert.Equal(560, l.GetCaretRect(new TextPosition(0)).X, 1);
        Assert.Equal(200, l.GetCaretRect(new TextPosition(1)).X, 1);
        Assert.Equal(0, l.GetCaretRect(new TextPosition(2)).X, 1);
    }

    [Theory]
    [InlineData("ffi", ParagraphDirection.LeftToRight)]
    [InlineData(LamAlef, ParagraphDirection.RightToLeft)]
    public void Emergency_wrapping_keeps_a_ligature_whole(string lig, ParagraphDirection dir)
    {
        var engine = EngineOf(Plain);
        float w = Lay(lig, Para(dir), engine: engine).Width;
        var l = Lay(lig + lig + lig, Para(dir, OverflowWrap.Anywhere), w * 1.5f, engine);
        Assert.Equal(new[] { lig, lig, lig }, Lines(l));
        Assert.Equal(3, Record(l).Glyphs.Sum(g => g.Run.Glyphs.Length));
        // 比一个连字还窄时整体溢出；min-content 也按整个连字计
        l.Layout(w / 2);
        Assert.Equal(new[] { lig, lig, lig }, Lines(l));
        Assert.Equal(w, l.MinIntrinsicWidth, 1);
    }

    [Theory]
    [InlineData("ffi", ParagraphDirection.LeftToRight, 1)]
    [InlineData("ffi", ParagraphDirection.LeftToRight, 2)]
    [InlineData(LamAlef, ParagraphDirection.RightToLeft, 1)]
    public void Segmented_painting_clips_the_ligature_to_each_segment(string lig, ParagraphDirection dir, int cut)
    {
        var l = Lay(lig, Para(dir), engine: EngineOf(Plain));
        var whole = Assert.Single(Record(l).Glyphs);
        float split = l.GetCaretRect(new TextPosition(cut)).X;
        int[] breaks = { cut }, labels = { 0, 1 };
        for (int label = 0; label < 2; label++)
        {
            var (clip, op) = Clipped(dc => l.Paint(dc, default, breaks, labels, label));
            Check(clip, op, leftPart: (label == 0) == (dir == ParagraphDirection.LeftToRight));
        }
        var (maskClip, maskOp) = Clipped(dc => l.PaintGlyphMask(dc, default, new Paint(Color.FromRgb(0, 0, 0)), new TextRange(0, cut)));
        Check(maskClip, maskOp, leftPart: dir == ParagraphDirection.LeftToRight);

        void Check(Rect clip, GlyphOp op, bool leftPart)
        {
            // 同一字形、同一位置，只在断点一侧裁剪
            Assert.Equal(whole.Run.Glyphs.ToArray(), op.Run.Glyphs.ToArray());
            Assert.Equal(whole.Origin.X + whole.Run.Positions[0].X, op.Origin.X + op.Run.Positions[0].X, 2);
            if (leftPart)
            {
                Assert.Equal(split, clip.Right, 2);
                Assert.True(clip.Left <= 0);
            }
            else
            {
                Assert.Equal(split, clip.Left, 2);
                Assert.True(clip.Right >= l.Width - 0.01f);
            }
        }
    }

    [Fact]
    public void Segment_breaks_between_glyphs_do_not_clip()
    {
        var l = Lay("affia", Para(), engine: EngineOf(Plain));
        int[] breaks = { 1, 4 }, labels = { 0, 1, 0 };
        for (int label = 0; label < 2; label++)
        {
            int k = label;
            Assert.DoesNotContain(DrawOp.ClipRect, Record(dc => l.Paint(dc, default, breaks, labels, k)).Ops);
        }
        Assert.Single(Record(dc => l.Paint(dc, default, breaks, labels, 1)).Glyphs);
    }

    [Fact]
    public void Shadows_of_a_split_ligature_are_clipped_with_their_offset()
    {
        var style = new TextStyle { FontSize = 1000, Shadows = new[] { new TextShadow(50, 0, 0, Color.FromRgb(255, 0, 0)) } };
        var l = Lay("ffi", Para(style: style), engine: EngineOf(Plain));
        int[] breaks = { 1 }, labels = { 0, 1 };
        var clips = Clips(dc => l.Paint(dc, default, breaks, labels, 0));
        Assert.Equal(2, clips.Count);
        Assert.Equal(760f / 3 + 50, clips[0].Right, 1);
        Assert.Equal(760f / 3, clips[1].Right, 1);
    }

    static (Rect Clip, GlyphOp Op) Clipped(Action<DrawingContext> paint) =>
        (Assert.Single(Clips(paint)), Assert.Single(Record(paint).Glyphs));

    static List<Rect> Clips(Action<DrawingContext> paint)
    {
        var dc = new DrawingContext();
        paint(dc);
        var result = new List<Rect>();
        var reader = dc.Finish().GetReader();
        while (reader.MoveNext())
            if (reader.Op == DrawOp.ClipRect) result.Add(reader.Read<ClipRectCmd>().Rect);
        return result;
    }
}
