using AwAUI.Graphics;

namespace AwAUI.Text.UnitTests.Layout;

public class IncrementalTailTests
{
    [Theory]
    [InlineData("test document 2026 ")]
    [InlineData("界面数据 Test 2026 测试 ")]
    [InlineData("连续的中文文本用于验证自动断行")]
    public void Tail_edits_match_full_layout_including_subsequent_resize(string token)
    {
        var prefix = string.Concat(Enumerable.Repeat(token, 100));
        var layout = Kit.Lay(prefix + "A", width: 180);
        foreach (var suffix in new[] { "B", "字", "英 new text 末尾", "Z", "", "ABC" })
        {
            var text = prefix + suffix;
            var old = new DrawingContext();
            layout.Paint(old, default);
            _ = old.Finish();
            Assert.True(layout.TryUpdateTextTail(text, out float top), suffix);
            Assert.True(top > 0);
            Assert.Equal(text, layout.Text);
            var reference = Kit.Lay(text, layout.Style, 180);
            foreach (float width in new[] { 180f, 117f, 180f })
            {
                layout.Layout(width);
                reference.Layout(width);
                Assert.Equal(reference.MinIntrinsicWidth, layout.MinIntrinsicWidth);
                Assert.Equal(reference.MaxIntrinsicWidth, layout.MaxIntrinsicWidth);
                Assert.Equal(reference.Width, layout.Width);
                Assert.Equal(reference.Height, layout.Height);
                Assert.Equal(reference.LineCount, layout.LineCount);
                for (int i = 0; i < reference.LineCount; i++) Assert.Equal(reference.GetLine(i), layout.GetLine(i));
                int last = layout.LineCount - 1;
                var hit = reference.HitTestLine(last, 13);
                Assert.Equal(hit, layout.HitTestLine(last, 13));
                Assert.Equal(reference.GetCaretRect(hit), layout.GetCaretRect(hit));
            }
        }
    }

    [Fact]
    public void Shared_or_complex_layout_rejects_incremental_edits_without_mutation()
    {
        string text = string.Concat(Enumerable.Repeat("mixed 中英 ", 100));
        var layout = Kit.Lay(text, width: 180);
        var original = Kit.Lines(layout);
        foreach (string suffix in new[] { "e\u0301", "\u05d0", "\ud83d\udc4b", "\nline" })
            Assert.False(layout.TryUpdateTextTail(text + suffix, out _));
        Assert.False(layout.TryUpdateTextTail("first " + text, out _));
        layout.MarkShared();
        Assert.False(layout.TryUpdateTextTail(text + "x", out _));
        Assert.Equal(text, layout.Text);
        Assert.Equal(original, Kit.Lines(layout));
    }

    [Fact]
    public void Changing_script_at_the_tail_does_not_allocate_a_whole_paragraph_per_edit()
    {
        string prefix = string.Concat(Enumerable.Repeat("界面数据 Test 2026 测试 ", 1800));
        string latin = prefix + "A", han = prefix + "文";
        var layout = Kit.Lay(latin, width: 760);
        void Update(string value)
        {
            Assert.True(layout.TryUpdateTextTail(value, out float top));
            Assert.True(top > layout.Height / 2);
        }
        Update(han);
        Update(latin);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 16; i++) Update((i & 1) == 0 ? han : latin);
        long bytes = (GC.GetAllocatedBytesForCurrentThread() - start) / 16;
        Assert.True(bytes < 256 * 1024, $"allocated {bytes} bytes per edit");
    }
}
