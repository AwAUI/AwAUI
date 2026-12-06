using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>CSS Values 5 <c>calc-size()</c> 布局求值测试：块、行内块、文本叶子、Flex、Grid、绝对定位与 box-sizing。</summary>
public class CalcSizeLayoutTests
{
    [Fact]
    public void Block_height_calc_size_auto_plus_offset()
    {
        var child = N(Block with { Height = 80 });
        var box = N(Block with { Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 1f, offsetPx: 20f) }, child);
        var sibling = N(Block with { Height = 10 });
        Run(N(Block, box, sibling), 400, 400);

        T.Eq(100, box.Height);
        T.Eq(100, sibling.Y);
    }

    [Fact]
    public void Block_height_calc_size_auto_scaled_respects_content_box_and_border_box()
    {
        // content-box: child 100, padding 10 each (pbH=20) -> size = 100, size * 0.5 = 50 -> border-box = 70
        var cb = N(Block with
        {
            BoxSizing = BoxSizing.ContentBox,
            Padding = new(10),
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        }, N(Block with { Height = 100 }));

        // border-box: child 100, padding 10 each (pbH=20) -> auto border-box = 120, size * 0.5 = 60 -> border-box = 60
        var bb = N(Block with
        {
            BoxSizing = BoxSizing.BorderBox,
            Padding = new(10),
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        }, N(Block with { Height = 100 }));

        Run(N(Block, cb, bb), 400, 400);
        T.Eq(70, cb.Height);
        T.Eq(60, bb.Height);
    }

    [Fact]
    public void Width_calc_size_min_content_max_content_and_fit_content()
    {
        // FakeText "aaa bb": min-content = 30, max-content = 60
        var minBox = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.MinContent, scale: 2f) }, Text("aaa bb"));
        var maxBox = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.MaxContent, scale: 1f, offsetPx: 20f) }, Text("aaa bb"));
        // Container width 45 -> fit-content = clamp(30, 45, 60) = 45; size - 10 = 35
        var fitBox = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.FitContent, scale: 1f, offsetPx: -10f) }, Text("aaa bb"));

        Run(N(Block with { Width = 45 }, minBox, maxBox, fitBox), 400, 400);
        T.Eq(60, minBox.Width);
        T.Eq(80, maxBox.Width);
        T.Eq(35, fitBox.Width);
    }

    [Fact]
    public void Width_calc_size_auto_uses_fill_for_block_and_shrink_to_fit_for_inline_block()
    {
        // Block in 400px container with margin 20px each -> auto width = 360 -> * 0.5 = 180
        var block = N(Block with
        {
            Margin = Margin(0, 20, 0, 20),
            Width = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        });
        // InlineBlock with "aaaa" (width 40) -> auto width = 40 -> + 20 = 60
        var inlineBlock = N(Block with
        {
            Display = Display.InlineBlock,
            Width = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 1f, offsetPx: 20f),
        }, Text("aaaa"));

        Run(N(Block with { Width = 400 }, block, inlineBlock), 400, 400);
        T.Eq(180, block.Width);
        T.Eq(60, inlineBlock.Width);
    }

    [Fact]
    public void Leaf_text_height_calc_size_auto_uses_wrapped_height_at_final_width()
    {
        // "aaa bbb ccc" in 40px width wraps into 3 lines (3 * 20 = 60px) -> size * 0.5 = 30px
        var leaf = Text("aaa bbb ccc", Block with
        {
            Width = 40,
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        });
        Run(N(Block, leaf), 400, 400);
        T.Size(leaf, 40, 30);
    }

    [Fact]
    public void Flex_containers_and_flex_basis_evaluate_calc_size()
    {
        // Row flex container with height: calc-size(auto, size + 20px)
        var rowItem = N(Block with { Width = 50, Height = 60 });
        var rowFlex = N(Row with { Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 1f, offsetPx: 20f) }, rowItem);

        // Column flex container with height: calc-size(auto, size * 0.5)
        var colFlex = N(Column with { Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f) },
            N(Block with { Height = 40 }),
            N(Block with { Height = 60 }));

        // Flex item with flex-basis: calc-size(min-content, size * 2)
        // "aaa bbb" min-content = 30 -> flex-basis = 60
        var basisItem = Text("aaa bbb", Block with
        {
            FlexGrow = 0,
            FlexShrink = 0,
            FlexBasis = Dimension.OfCalcSize(CalcSizeBasis.MinContent, scale: 2f),
        });
        var basisRow = N(Row with { Width = 300 }, basisItem);

        Run(N(Block, rowFlex, colFlex, basisRow), 400, 400);
        T.Eq(80, rowFlex.Height);
        T.Eq(50, colFlex.Height);
        T.Eq(60, basisItem.Width);
    }

    [Fact]
    public void Grid_and_absolute_evaluate_calc_size()
    {
        var grid = N(Block with
        {
            Display = Display.Grid,
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        }, N(Block with { Height = 100 }));

        // Absolute with top & bottom inset -> auto height = 200 - 20 - 20 = 160 -> * 0.5 = 80
        var absStretched = N(Block with
        {
            Position = Position.Absolute,
            Inset = Inset(top: 20, bottom: 20, left: 0),
            Width = 50,
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 0.5f),
        });
        // Absolute content-sized -> child 90 -> + 10 = 100
        var absContent = N(Block with
        {
            Position = Position.Absolute,
            Inset = Inset(top: 0, left: 100),
            Width = 50,
            Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 1f, offsetPx: 10f),
        }, N(Block with { Height = 90 }));

        var container = N(Block with { Position = Position.Relative, Width = 300, Height = 200 }, absStretched, absContent);
        Run(N(Block, grid, container), 400, 400);

        T.Eq(50, grid.Height);
        T.Eq(80, absStretched.Height);
        T.Eq(100, absContent.Height);
    }

    [Fact]
    public void Calc_size_length_percent_any_and_negative_clamping()
    {
        var lengthBasis = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.Length, scale: 1f, offsetPx: 20f, basisValue: 100f) });
        var percentBasis = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.Percent, scale: 0.5f, offsetPx: 10f, basisValue: 50f) });
        var anyBasis = N(Block with { Width = Dimension.OfCalcSize(CalcSizeBasis.Any, scale: 0f, offsetPx: 75f) });
        var clampedNeg = N(Block with { Height = Dimension.OfCalcSize(CalcSizeBasis.Auto, scale: 1f, offsetPx: -200f) }, N(Block with { Height = 30 }));
        // Definite height clamped by max-height: calc-size(max-content, size * 0.5)
        var maxClamped = N(Block with
        {
            Height = 200,
            MaxHeight = Dimension.OfCalcSize(CalcSizeBasis.MaxContent, scale: 0.5f),
        }, N(Block with { Height = 100 }));

        Run(N(Block with { Width = 400 }, lengthBasis, percentBasis, anyBasis, clampedNeg, maxClamped), 400, 400);
        T.Eq(120, lengthBasis.Width);
        T.Eq(110, percentBasis.Width); // 50% of 400 = 200 -> * 0.5 + 10 = 110
        T.Eq(75, anyBasis.Width);
        T.Eq(0, clampedNeg.Height);
        T.Eq(50, maxClamped.Height);
    }
}
