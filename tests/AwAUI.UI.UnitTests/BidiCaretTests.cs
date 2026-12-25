using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Text;

namespace AwAUI.UI.UnitTests;

/// <summary>插入点的视觉移动与亲和性：双向文本中的左右键、软换行处的两个显示位置，以及只读选区端点。测试引擎每个字符宽 14px。</summary>
[Collection(nameof(ShortcutConventionsCollection))]
public class BidiCaretTests
{
    const string Mixed = "abאבגcd";   // 显示为 a b ג ב א c d

    static TextInputFixture Create(string value, bool multiline = false, string css = "input { width: 300px }")
    {
        var f = new TextInputFixture(_ => new Div
        {
            Children = { multiline ? new TextArea { Id = "in", Value = value } : new Input { Id = "in", Value = value } },
        }, css);
        f.Focus();
        return f;
    }

    /// <summary>插入点相对文字起点的列（以字符宽为单位）与行。</summary>
    static (int Column, int Row) Caret(TextInputFixture f)
    {
        f.Frame();
        var input = f.Input();
        var line = input.CaretLocal.Height;
        return ((int)MathF.Round((input.CaretLocal.X - input.TextOriginLocal.X) / 14f), (int)MathF.Round((input.CaretLocal.Y - input.TextOriginLocal.Y) / line));
    }

    [Fact]
    public void Arrow_keys_move_the_caret_in_visual_order()
    {
        var f = Create(Mixed);
        f.Input().SetSelectionRange(0, 0);
        for (int column = 1; column <= 7; column++)
        {
            f.Key(PhysicalKey.ArrowRight);
            Assert.Equal((column, 0), Caret(f));
        }
        Assert.Equal(7, f.Input().SelectionFocus);
        for (int column = 6; column >= 0; column--)
        {
            f.Key(PhysicalKey.ArrowLeft);
            Assert.Equal((column, 0), Caret(f));
        }
        Assert.Equal(0, f.Input().SelectionFocus);
    }

    [Fact]
    public void Shift_arrow_extends_the_selection_visually()
    {
        var f = Create(Mixed);
        f.Input().SetSelectionRange(2, 2);
        f.Key(PhysicalKey.ArrowRight, KeyModifiers.Shift);   // 越过视觉上最左的 ג（下标 4）
        Assert.Equal((2, 4), (f.Input().SelectionStart, f.Input().SelectionEnd));
        Assert.Equal((3, 0), Caret(f));
    }

    [Fact]
    public void Rtl_input_moves_left_through_the_text()
    {
        var f = Create("אבג", css: "input { width: 300px; direction: rtl }");
        f.Input().SetSelectionRange(0, 0);
        f.Key(PhysicalKey.ArrowRight);
        Assert.Equal(0, f.Input().SelectionFocus);
        f.Key(PhysicalKey.ArrowLeft);
        Assert.Equal(1, f.Input().SelectionFocus);
        // 折叠选区与按词移动也按屏幕方向
        f.Input().SetSelectionRange(1, 3);
        f.Key(PhysicalKey.ArrowRight);
        Assert.Equal(1, f.Input().SelectionFocus);
        f.Key(PhysicalKey.ArrowLeft, Shortcuts.UseMacConventions ? KeyModifiers.Alt : KeyModifiers.Control);
        Assert.Equal(3, f.Input().SelectionFocus);
    }

    [Fact]
    public void Home_and_end_work_in_a_single_line_input()
    {
        var f = Create(Mixed);
        f.Key(PhysicalKey.Home);
        Assert.Equal(0, f.Input().SelectionFocus);
        Assert.Equal((0, 0), Caret(f));
        f.Key(PhysicalKey.End);
        Assert.Equal(7, f.Input().SelectionFocus);
        Assert.Equal((7, 0), Caret(f));
    }

    [Fact]
    public void Clicking_either_side_of_a_direction_boundary_places_the_caret_there()
    {
        var f = Create(Mixed);
        // 下标 2 有两个显示位置：b 之后（第 2 列）与 א 之前（第 5 列）
        float y = f.Input().BoundingRect.Y + f.Input().BoundingRect.Height / 2;
        float x0 = f.Input().BoundingRect.X + f.Input().TextOriginLocal.X;
        f.Click(x0 + 14 * 2 - 3, y);
        Assert.Equal((2, 0), Caret(f));
        int left = f.Input().SelectionFocus;
        f.Click(x0 + 14 * 5 - 3, y);
        Assert.Equal((5, 0), Caret(f));
        Assert.Equal(2, left);
        Assert.Equal(2, f.Input().SelectionFocus);
    }

    static TextInputFixture Wrapped() =>
        // 内容盒宽 5 个字符："aaaa bbbb" 折成 "aaaa " 与 "bbbb"
        Create("aaaa bbbb", multiline: true, css: "textarea { width: 70px; min-width: 0; height: 80px; padding: 0; border: 0; box-sizing: content-box }");

    [Fact]
    public void Home_on_a_soft_wrapped_line_stays_on_that_line()
    {
        var f = Wrapped();
        Assert.Equal((4, 1), Caret(f));
        f.Key(PhysicalKey.Home);
        Assert.Equal(5, f.Input().SelectionFocus);
        Assert.Equal((0, 1), Caret(f));
        f.Key(PhysicalKey.ArrowUp);
        Assert.Equal((0, 0), Caret(f));
        f.Key(PhysicalKey.End);
        Assert.Equal(5, f.Input().SelectionFocus);
        Assert.Equal(0, Caret(f).Row);
        // 从行尾继续向下：仍按行尾的列
        f.Key(PhysicalKey.Home);
        Assert.Equal((0, 0), Caret(f));
    }

    [Fact]
    public void Arrow_keys_do_not_stop_twice_at_a_soft_wrap()
    {
        var f = Wrapped();
        f.Input().SetSelectionRange(0, 0);
        f.Frame();
        for (int i = 1; i <= 9; i++)
        {
            f.Key(PhysicalKey.ArrowRight);
            Assert.Equal(i, f.Input().SelectionFocus);
            if (i == 5) Assert.Equal((0, 1), Caret(f));
        }
        for (int i = 8; i >= 0; i--)
        {
            f.Key(PhysicalKey.ArrowLeft);
            Assert.Equal(i, f.Input().SelectionFocus);
        }
        // 停在行尾（End）时再按右键：前进一个字符，而不是只跳到下一行行首
        f.Key(PhysicalKey.End);
        f.Key(PhysicalKey.ArrowRight);
        Assert.Equal(6, f.Input().SelectionFocus);
    }

    [Fact]
    public void Arrow_right_stops_at_visual_end_of_mixed_arabic_and_digits()
    {
        var f = Create("abc العربية 123");
        f.Input().SetSelectionRange(0, 0);
        for (int column = 1; column <= 15; column++)
        {
            f.Key(PhysicalKey.ArrowRight);
            Assert.Equal((column, 0), Caret(f));
        }
        int endFocus = f.Input().SelectionFocus;
        for (int i = 0; i < 6; i++)
        {
            f.Key(PhysicalKey.ArrowRight);
            Assert.Equal((15, 0), Caret(f));
            Assert.Equal(endFocus, f.Input().SelectionFocus);
        }
    }

    [Fact]
    public void Arrow_keys_cross_soft_wrap_into_and_out_of_rtl_line()
    {
        // 内容盒宽 5 个字符："aaaa العربية" 软换行为 "aaaa "（第 0 行）与 "العربية"（第 1 行）
        var f = Create("aaaa العربية", multiline: true,
            css: "textarea { width: 100px; min-width: 0; height: 80px; padding: 0; border: 0; box-sizing: content-box }");
        f.Input().SetSelectionRange(0, 0);
        f.Frame();
        // 连续按右键走完两行，不跳过第 1 行并在末尾稳定停留
        var visitedRow1Cols = new List<int>();
        for (int i = 0; i < 20; i++)
        {
            f.Key(PhysicalKey.ArrowRight);
            var c = Caret(f);
            if (c.Row == 1) visitedRow1Cols.Add(c.Column);
        }
        Assert.Contains(0, visitedRow1Cols);
        Assert.Equal((7, 1), Caret(f));

        // 连续按左键从第 1 行最右端退回第 0 行最左端，不得被困在第 1 行死循环
        for (int i = 0; i < 20; i++)
            f.Key(PhysicalKey.ArrowLeft);
        Assert.Equal((0, 0), Caret(f));
    }

    [Fact]
    public void Typing_after_a_click_keeps_the_caret_next_to_the_typed_text()
    {
        var f = Create(Mixed);
        f.Key(PhysicalKey.Home);
        f.Type("x");
        Assert.Equal((1, 0), Caret(f));
        Assert.Equal(TextAffinity.Upstream, f.Input().FocusAffinity);
    }

    [Fact]
    public void Password_caret_moves_over_masked_characters()
    {
        var f = new TextInputFixture(_ => new Div { Children = { new Input { Id = "in", InputType = "password", Value = "a👍🏽b" } } }, "input { width: 300px }");
        f.Focus();
        f.Key(PhysicalKey.ArrowLeft);
        Assert.Equal(5, f.Input().SelectionFocus);
        f.Key(PhysicalKey.ArrowLeft);
        Assert.Equal(1, f.Input().SelectionFocus);
        f.Key(PhysicalKey.ArrowRight);
        Assert.Equal(5, f.Input().SelectionFocus);
    }

    [Fact]
    public void Read_only_selection_endpoints_follow_the_logical_ends()
    {
        var h = new PipelineHarness(new Div { Children = [new Text(Mixed) { Id = "t" }, new Text("אבג") { Id = "r" }] }, "");
        h.Frame();
        var t = h.El("t");
        var r = h.El("r");
        float x = t.BoundingRect.X;

        // "bאב"：两段不相邻的矩形 [1,2) 与 [3,5)，终点在 ב 的左侧（第 3 列），不在最右边
        Assert.True(h.Root.Selection.Select(t, 1, 4));
        Assert.True(h.Root.Selection.TryGetSelectionEndpoints(out var start, out var end));
        Assert.Equal(x + 14, start.X, 0.5f);
        Assert.Equal(x + 14 * 3, end.X, 0.5f);

        // 纯从右到左：起点在右、终点在左
        Assert.True(h.Root.Selection.Select(r, 0, 2));
        Assert.True(h.Root.Selection.TryGetSelectionEndpoints(out start, out end));
        Assert.Equal(r.BoundingRect.X + 14 * 3, start.X, 0.5f);
        Assert.Equal(r.BoundingRect.X + 14, end.X, 0.5f);

        // 跨元素：起点取第一个元素、终点取最后一个元素
        Assert.True(h.Root.Selection.Select(t, 1, r, 1));
        Assert.True(h.Root.Selection.TryGetSelectionEndpoints(out start, out end));
        Assert.Equal(x + 14, start.X, 0.5f);
        Assert.Equal(r.BoundingRect.X + 14 * 2, end.X, 0.5f);
        Assert.True(end.Y > start.Y);
    }
}
