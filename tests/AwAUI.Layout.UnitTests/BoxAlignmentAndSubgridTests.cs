using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>
/// Box Alignment 溢出保护（<c>safe</c>/<c>unsafe</c>）、基线修饰符（<c>first baseline</c>/<c>last baseline</c>）
/// 以及 CSS Grid Level 2 <c>subgrid</c>（列/行/双轴/嵌套、固有尺寸、MBP、gap 继承与覆盖、命名线、非网格父级回退）布局测试。
/// </summary>
public class BoxAlignmentAndSubgridTests
{
    static LayoutStyle G(GridTrackList? cols = null, GridTrackList? rows = null) =>
        LayoutStyle.Default with { Display = Display.Grid, GridTemplateColumns = cols, GridTemplateRows = rows };

    static GridTrackList L(params GridTrackSize[] t) => GridTrackList.Of(t);

    static LayoutStyle Item(GridLine rs = default, GridLine re = default, GridLine cs = default, GridLine ce = default) =>
        Block with { GridRowStart = rs, GridRowEnd = re, GridColumnStart = cs, GridColumnEnd = ce };

    /// <summary>多行叶子：固定 N 行，每行高 20、首行基线 16、末行基线 (N-1)*20 + 16。</summary>
    sealed class MultiLineLeaf : LayoutMeasure
    {
        readonly float _width;
        readonly int _lines;
        public MultiLineLeaf(float width, int lines) { _width = width; _lines = lines; }
        public override Size Measure(LayoutNode node, in MeasureConstraints c) => new(_width, _lines * 20f);
        public override float GetBaseline(LayoutNode node, Size contentSize) => 16f;
        public override float GetLastBaseline(LayoutNode node, Size contentSize) => (_lines - 1) * 20f + 16f;
    }

    static LayoutNode Lines(float width, int lines, LayoutStyle? style = null) =>
        new(style ?? Block) { Measure = new MultiLineLeaf(width, lines) };

    // ======================================================================
    // Flex: safe / unsafe overflow alignment
    // ======================================================================

    [Fact]
    public void Flex_justify_content_safe_center_falls_back_to_start_on_overflow()
    {
        // 容器宽 100，不可收缩项目宽 160（自由空间 -60）
        var safeItem = N(Block with { Width = 160, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, JustifyContent = JustifyContent.Center | JustifyContent.Safe }, safeItem));
        T.Eq(0, safeItem.X);

        var unsafeItem = N(Block with { Width = 160, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, JustifyContent = JustifyContent.Center | JustifyContent.Unsafe }, unsafeItem));
        T.Eq(-30, unsafeItem.X);

        // 未溢出时 safe center 正常居中
        var fitItem = N(Block with { Width = 40, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, JustifyContent = JustifyContent.Center | JustifyContent.Safe }, fitItem));
        T.Eq(30, fitItem.X);
    }

    [Fact]
    public void Flex_justify_content_safe_end_and_row_reverse_fall_back_to_writing_start()
    {
        var a = N(Block with { Width = 160, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, JustifyContent = JustifyContent.FlexEnd | JustifyContent.Safe }, a));
        T.Eq(0, a.X);

        // LTR + row-reverse：书写方向起始侧仍是物理左侧（x = 0），不能向左侧溢出
        var revSafe = N(Block with { Width = 160, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, FlexDirection = FlexDirection.RowReverse, JustifyContent = JustifyContent.Center | JustifyContent.Safe }, revSafe));
        T.Eq(0, revSafe.X);

        // RTL + row：书写方向起始侧是物理右侧，溢出应向左侧（x = -60，右边缘贴 100）
        var rtlSafe = N(Block with { Width = 160, Height = 20, FlexShrink = 0 });
        Run(N(Row with { Width = 100, Height = 20, Direction = Direction.Rtl, JustifyContent = JustifyContent.Center | JustifyContent.Safe }, rtlSafe));
        T.Eq(-60, rtlSafe.X);
    }

    [Fact]
    public void Flex_align_items_and_align_self_safe_prevent_top_overflow()
    {
        var safeCenter = N(Block with { Width = 20, Height = 100, AlignSelf = AlignSelf.Center | AlignSelf.Safe });
        var unsafeCenter = N(Block with { Width = 20, Height = 100, AlignSelf = AlignSelf.Center | AlignSelf.Unsafe });
        var safeEnd = N(Block with { Width = 20, Height = 100, AlignSelf = AlignSelf.FlexEnd | AlignSelf.Safe });
        var inherited = N(Block with { Width = 20, Height = 100 });
        Run(N(Row with { Width = 200, Height = 40, AlignItems = AlignItems.End | AlignItems.Safe }, safeCenter, unsafeCenter, safeEnd, inherited));
        T.Eq(0, safeCenter.Y);
        T.Eq(-30, unsafeCenter.Y);
        T.Eq(0, safeEnd.Y);
        T.Eq(0, inherited.Y);
    }

    [Fact]
    public void Flex_align_content_safe_prevents_top_overflow_on_wrapped_lines()
    {
        var a = N(Block with { Width = 60, Height = 40 });
        var b = N(Block with { Width = 60, Height = 40 });
        Run(N(Row with { Width = 100, Height = 50, FlexWrap = FlexWrap.Wrap, AlignContent = AlignContent.Center | AlignContent.Safe }, a, b));
        // 两行总高 80 > 容器高 50 → safe 回退到顶部 y = 0
        T.Eq(0, a.Y);
        T.Eq(40, b.Y);

        var c = N(Block with { Width = 60, Height = 40 });
        var d = N(Block with { Width = 60, Height = 40 });
        Run(N(Row with { Width = 100, Height = 50, FlexWrap = FlexWrap.Wrap, AlignContent = AlignContent.Center | AlignContent.Unsafe }, c, d));
        T.Eq(-15, c.Y);
        T.Eq(25, d.Y);
    }

    // ======================================================================
    // Flex: last baseline alignment
    // ======================================================================

    [Fact]
    public void Flex_align_items_last_baseline_aligns_bottom_lines()
    {
        // A：3 行（高 60，最后基线 56，下方 4）
        // B：1 行 + padding-bottom 10（高 30，最后基线 16，下方 14）
        // 共享最后基线组：maxLastAbove = 56，maxLastBelow = 14 → 行高 70，共享最后基线 y = 56
        // A.Y = 56 - 56 = 0（末行基线 56），B.Y = 56 - 16 = 40（末行基线 56，底边 70）
        var a = Lines(30, 3);
        var b = Lines(30, 1, Block with { Padding = new(0, 0, 10, 0) });
        var root = N(Row with { Width = 200, AlignItems = AlignItems.LastBaseline }, a, b);
        Run(root);
        T.Size(root, 200, 70);
        T.Eq(0, a.Y);
        T.Eq(40, b.Y);
    }

    [Fact]
    public void Flex_align_items_last_baseline_in_fixed_height_aligns_to_end()
    {
        // 容器固定高 100：maxLastBelow = 14 → 共享最后基线 y = 100 - 14 = 86
        // A（最后基线 56）：Y = 86 - 56 = 30；B（最后基线 16）：Y = 86 - 16 = 70
        var a = Lines(30, 3);
        var b = Lines(30, 1, Block with { Padding = new(0, 0, 10, 0) });
        Run(N(Row with { Width = 200, Height = 100, AlignItems = AlignItems.LastBaseline }, a, b));
        T.Eq(30, a.Y);
        T.Eq(70, b.Y);
    }

    [Fact]
    public void Flex_last_baseline_uses_nested_block_and_flex_last_baselines()
    {
        // nestedBlock 内两行：高 40，最后基线 = 20 + 16 = 36
        var nestedBlock = N(Block with { Width = 40 }, Lines(40, 1), Lines(40, 1));
        var single = Lines(30, 1); // 高 20，最后基线 16
        Run(N(Row with { Width = 200, AlignItems = AlignItems.LastBaseline }, nestedBlock, single));
        T.Eq(0, nestedBlock.Y);
        T.Eq(20, single.Y); // 20 + 16 == 36
    }

    // ======================================================================
    // Grid: safe / unsafe & first / last baseline
    // ======================================================================

    [Fact]
    public void Grid_content_and_item_safe_alignment_prevent_start_overflow()
    {
        // justify-content / align-content：轨道总宽 200 > 容器宽 100
        var a = N(Block with { Width = 50, Height = 20 });
        var gSafe = N(G(L(200), L(120)) with
        {
            Width = 100, Height = 60,
            JustifyContent = JustifyContent.Center | JustifyContent.Safe,
            AlignContent = AlignContent.End | AlignContent.Safe,
        }, a);
        Run(gSafe);
        T.Eq(0, a.X);
        T.Eq(0, a.Y);

        var b = N(Block with { Width = 50, Height = 20 });
        var gUnsafe = N(G(L(200), L(120)) with
        {
            Width = 100, Height = 60,
            JustifyContent = JustifyContent.Center | JustifyContent.Unsafe,
            AlignContent = AlignContent.End | AlignContent.Unsafe,
        }, b);
        Run(gUnsafe);
        T.Eq(-50, b.X);
        T.Eq(-60, b.Y);

        // justify-self / align-self：子项 120x80 溢出 60x40 单元格
        var cellSafe = N(Block with
        {
            Width = 120, Height = 80,
            JustifySelf = JustifySelf.Center | JustifySelf.Safe,
            AlignSelf = AlignSelf.End | AlignSelf.Safe,
        });
        var cellUnsafe = N(Block with
        {
            Width = 120, Height = 80,
            JustifySelf = JustifySelf.Center | JustifySelf.Unsafe,
            AlignSelf = AlignSelf.End | AlignSelf.Unsafe,
        });
        Run(N(G(L(60, 60), L(40)), cellSafe, cellUnsafe));
        T.Eq(0, cellSafe.X);
        T.Eq(0, cellSafe.Y);
        T.Eq(60 - 30, cellUnsafe.X);
        T.Eq(-40, cellUnsafe.Y);
    }

    [Fact]
    public void Grid_first_and_last_baseline_alignment_in_rows()
    {
        // 第一基线：A padding-top 10（基线 26，高 30），B 基线 16（高 20）→ B 下移 10，行高 30
        var a1 = Lines(40, 1, Block with { Padding = new(10, 0, 0, 0) });
        var b1 = Lines(40, 1);
        var g1 = N(G(L(50, 50)) with { AlignItems = AlignItems.Baseline }, a1, b1);
        Run(N(Block, g1), 200);
        T.Eq(0, a1.Y);
        T.Eq(10, b1.Y);
        T.Eq(30, g1.Height);

        // 最后基线：A 3 行（高 60，最后基线 56，下方 4），B 1 行 + padding-bottom 10（高 30，最后基线 16，下方 14）
        // 自动行高 = 56 + 14 = 70；A.Y = 0，B.Y = 40
        var a2 = Lines(40, 3);
        var b2 = Lines(40, 1, Block with { Padding = new(0, 0, 10, 0) });
        var g2 = N(G(L(50, 50)) with { AlignItems = AlignItems.LastBaseline }, a2, b2);
        Run(N(Block, g2), 200);
        T.Eq(0, a2.Y);
        T.Eq(40, b2.Y);
        T.Eq(70, g2.Height);

        // 固定行高 100 时，last baseline 贴底：共享最后基线 y = 86 → A.Y = 30，B.Y = 70
        var a3 = Lines(40, 3);
        var b3 = Lines(40, 1, Block with { Padding = new(0, 0, 10, 0) });
        Run(N(G(L(50, 50), L(100)) with { AlignItems = AlignItems.LastBaseline }, a3, b3));
        T.Eq(30, a3.Y);
        T.Eq(70, b3.Y);
    }

    // ======================================================================
    // CSS Grid Level 2: subgrid
    // ======================================================================

    [Fact]
    public void Column_subgrid_inherits_parent_columns_and_keeps_independent_rows()
    {
        var pItem = N(Item(rs: 1, cs: 1) with { Height = 20 });
        var c1 = N(Block with { Height = 30 });
        var c2 = N(Block with { Height = 30 });
        var c3 = N(Block with { Height = 25 });
        var sub = N(G(cols: GridTrackList.Subgrid) with
        {
            GridColumnStart = 2, GridColumnEnd = 4, // 跨第 2、3 列（100px、200px）
            GridRowStart = 1,
            RowGap = 5,
        }, c1, c2, c3);
        var parent = N(G(L(50, 100, 200), L(GridTrackSize.Auto)) with { ColumnGap = 10 }, pItem, sub);
        Run(N(Block, parent), 500);

        // sub 占第 2、3 列：起点 50 + 10 = 60，宽 100 + 10 + 200 = 310；自身两行 30 + 5 + 25 = 60
        Box(sub, 60, 0, 310, 60);
        // c1 在 sub 第 1 列（宽 100），c2 在 sub 第 2 列（起点 100 + 10 = 110，宽 200），c3 换行到第 2 行第 1 列
        Box(c1, 0, 0, 100, 30);
        Box(c2, 110, 0, 200, 30);
        Box(c3, 0, 35, 100, 25);
        T.Eq(60, parent.Height);
    }

    [Fact]
    public void Row_subgrid_inherits_parent_rows_and_keeps_independent_columns()
    {
        var c1 = N(Block);
        var c2 = N(Block);
        var sub = N(G(cols: L(80), rows: GridTrackList.Subgrid) with
        {
            GridColumnStart = 1,
            GridRowStart = 1, GridRowEnd = 3, // 跨父网格第 1、2 行（40px、60px）
        }, c1, c2);
        var parent = N(G(L(100), L(40, 60)) with { RowGap = 10 }, sub);
        Run(N(Block, parent), 300);

        Box(sub, 0, 0, 100, 110);
        Box(c1, 0, 0, 80, 40);
        Box(c2, 0, 50, 80, 60);
    }

    [Fact]
    public void Dual_axis_subgrid_inherits_both_columns_and_rows()
    {
        var a = N(Block);
        var b = N(Block);
        var c = N(Block);
        var d = N(Block);
        var sub = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid) with
        {
            GridColumnStart = 2, GridColumnEnd = 4, // 父列 2、3：80px、120px
            GridRowStart = 2, GridRowEnd = 4,       // 父行 2、3：30px、50px
        }, a, b, c, d);
        var parent = N(G(L(40, 80, 120), L(20, 30, 50)) with { ColumnGap = 10, RowGap = 6 }, sub);
        Run(N(Block, parent), 400);

        Box(sub, 50, 26, 210, 86);
        Box(a, 0, 0, 80, 30);
        Box(b, 90, 0, 120, 30);
        Box(c, 0, 36, 80, 50);
        Box(d, 90, 36, 120, 50);
    }

    [Fact]
    public void Subgrid_items_contribute_to_parent_intrinsic_column_and_row_sizing()
    {
        // 父网格两列 auto auto、两行 auto auto，均由子网格中的子项撑开
        var a = N(Block with { Width = 70, Height = 25 });
        var b = N(Block with { Width = 130, Height = 45 });
        var c = N(Block with { Width = 50, Height = 35 });
        var sub = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            GridRowStart = 1, GridRowEnd = 3,
        }, a, b, c);
        var parent = N(G(L(GridTrackSize.Auto, GridTrackSize.Auto), L(GridTrackSize.Auto, GridTrackSize.Auto)) with
        {
            Display = Display.InlineGrid,
            ColumnGap = 10,
            RowGap = 8,
        }, sub);
        Run(N(Block, parent), 500);

        // 列 0 = max(70, 50) = 70，列 1 = 130 → 宽 70 + 10 + 130 = 210
        // 行 0 = max(25, 45) = 45，行 1 = 35 → 高 45 + 8 + 35 = 88
        T.Size(parent, 210, 88);
        Box(a, 0, 0, 70, 25);
        Box(b, 80, 0, 130, 45);
        Box(c, 0, 53, 50, 35); // 显式 Width = 50 不拉伸，所在列仍为 70 宽
    }

    [Fact]
    public void Subgrid_margin_border_padding_affect_first_and_last_tracks()
    {
        // 固定父列 100 / 100 / 100，gap 10；子网格跨 1..4，左 MBP = 5+2+13 = 20，右 MBP = 6+4+10 = 20
        var c0 = N(Block with { Height = 20 });
        var c1 = N(Block with { Height = 20 });
        var c2 = N(Block with { Height = 20 });
        var sub = N(G(cols: GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 4,
            Margin = Margin(0, 6, 0, 5),
            Border = new(0, 4, 0, 2),
            Padding = new(0, 10, 0, 13),
        }, c0, c1, c2);
        var parent = N(G(L(100, 100, 100)) with { ColumnGap = 10 }, sub);
        Run(N(Block, parent), 500);

        // sub 边框盒：x = 5（左外边距），宽 = 320 - 5 - 6 = 309；内容起点在 sub 内 = 2 + 13 = 15（父坐标 20）
        Box(sub, 5, 0, 309, 20);
        // c0：在 sub 内 x = 15，宽 100 - 20 = 80（绝对 20..100，右缘与父列 0 齐平）
        // c1：在 sub 内 x = 15 + 90 = 105，宽 100（绝对 110..210，与父列 1 完全齐平）
        // c2：在 sub 内 x = 15 + 200 = 215，宽 100 - 20 = 80（绝对 220..300，左缘与父列 2 齐平）
        Box(c0, 15, 0, 80, 20);
        Box(c1, 105, 0, 100, 20);
        Box(c2, 215, 0, 80, 20);

        // 固有尺寸：auto auto 父列 + 子网格左右 MBP 各 20，子项宽 50 / 60 → 父列应为 70 / 80
        var i0 = N(Block with { Width = 50, Height = 10 });
        var i1 = N(Block with { Width = 60, Height = 10 });
        var subAuto = N(G(cols: GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            Margin = Margin(0, 10, 0, 10),
            Padding = new(0, 10, 0, 10),
        }, i0, i1);
        var pAuto = N(G(L(GridTrackSize.Auto, GridTrackSize.Auto)) with
        {
            Display = Display.InlineGrid,
            ColumnGap = 10,
        }, subAuto);
        Run(N(Block, pAuto), 500);
        // 父总宽 = 70 + 10 + 80 = 160；sub 边框盒 x = 10，宽 140；i0 宽 50，i1 宽 60
        T.Size(pAuto, 160, 10);
        Box(subAuto, 10, 0, 140, 10);
        Box(i0, 10, 0, 50, 10);
        Box(i1, 70, 0, 60, 10);
    }

    [Fact]
    public void Subgrid_gap_inherits_when_normal_and_overrides_when_explicit()
    {
        // 父网格两列 100 / 100，column-gap: 20 → [0..100], [120..220]
        // 子网格显式 column-gap: 0 → halfDiff = -10 → 子网格轨道 [0..110], [110..220]（间距为 0）
        var a0 = N(Block with { Height = 10 });
        var b0 = N(Block with { Height = 10 });
        var subZero = N(G(cols: GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            ColumnGap = 0, // 显式覆盖为 0
        }, a0, b0);
        Run(N(G(L(100, 100)) with { ColumnGap = 20 }, subZero));
        Box(a0, 0, 0, 110, 10);
        Box(b0, 110, 0, 110, 10);

        // 子网格显式 column-gap: 40 → halfDiff = +10 → 子网格轨道 [0..90], [130..220]（间距为 40）
        var a40 = N(Block with { Height = 10 });
        var b40 = N(Block with { Height = 10 });
        var subWide = N(G(cols: GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            ColumnGap = 40,
        }, a40, b40);
        Run(N(G(L(100, 100)) with { ColumnGap = 20 }, subWide));
        Box(a40, 0, 0, 90, 10);
        Box(b40, 130, 0, 90, 10);
    }

    [Fact]
    public void Subgrid_inherits_and_merges_line_names_and_clamps_out_of_bounds_items()
    {
        // 父网格：[p0] 50px [p1] 80px [p2] 120px [p3]
        var pCols = new GridTrackList(new[]
        {
            new GridTrackRepeat(GridRepeatKind.Count, 1,
                new GridTrackSize[] { 50, 80, 120 },
                new[] { new[] { "p0" }, new[] { "p1" }, new[] { "p2" }, new[] { "p3" } }),
        });
        // 子网格跨父线 p1..p3（2 列：80px、120px），并添加自身线名 [s0] repeat(auto-fill, [x])
        var subCols = GridTrackList.CreateSubgrid(new[]
        {
            new GridSubgridLineNames(GridRepeatKind.Count, 1, new[] { new[] { "s0" } }),
            new GridSubgridLineNames(GridRepeatKind.AutoFill, 1, new[] { new[] { "x" } }),
        });
        // a 用父线名 p2 / p3（第 2 列 120px）；b 用子网格线名 s0 / x（第 1 列 80px）；c 越界 5 / 7 钳制到最后一列
        var a = N(Item(rs: 1, cs: GridLine.Named("p2"), ce: GridLine.Named("p3")) with { Height = 10 });
        var b = N(Item(rs: 1, cs: GridLine.Named("s0"), ce: GridLine.Named("x")) with { Height = 10 });
        var c = N(Item(rs: 2, cs: 5, ce: 7) with { Height = 10 });
        var sub = N(G(cols: subCols) with { GridColumnStart = GridLine.Named("p1"), GridColumnEnd = GridLine.Named("p3") }, a, b, c);
        Run(N(G(pCols), sub));

        Box(sub, 50, 0, 200, 20);
        Box(a, 80, 0, 120, 10);
        Box(b, 0, 0, 80, 10);
        Box(c, 80, 10, 120, 10);
    }

    [Fact]
    public void Nested_subgrid_propagates_intrinsic_sizing_and_mbp_across_three_levels()
    {
        // Grandparent (auto auto, gap 10) -> Mid subgrid (padding-left 10) -> Inner subgrid (padding-left 5, padding-right 15)
        var leaf0 = N(Block with { Width = 40, Height = 20 });
        var leaf1 = N(Block with { Width = 60, Height = 30 });
        var inner = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            GridRowStart = 1, GridRowEnd = 2,
            Padding = new(0, 15, 0, 5),
        }, leaf0, leaf1);
        var mid = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid) with
        {
            GridColumnStart = 1, GridColumnEnd = 3,
            GridRowStart = 1, GridRowEnd = 2,
            Padding = new(0, 0, 0, 10),
        }, inner);
        var grand = N(G(L(GridTrackSize.Auto, GridTrackSize.Auto), L(GridTrackSize.Auto)) with
        {
            Display = Display.InlineGrid,
            ColumnGap = 10,
        }, mid);
        Run(N(Block, grand), 500);

        // 列 0 = 40 + 5 + 10 = 55；列 1 = 60 + 15 = 75；grand 总宽 = 55 + 10 + 75 = 140，高 30
        T.Size(grand, 140, 30);
        Box(mid, 0, 0, 140, 30);
        Box(inner, 10, 0, 130, 30);
        // leaf0 绝对 X = 10 + 5 = 15，宽 40（右缘 55 == 列 0 末端）
        // leaf1 绝对 X = 10 + 55 = 65（即 55 + 10 gap），宽 60（右缘 125，距 140 留 15 padding-right）
        Box(leaf0, 5, 0, 40, 20);
        Box(leaf1, 55, 0, 60, 30);
    }

    [Fact]
    public void Subgrid_without_grid_parent_falls_back_to_none()
    {
        var a = N(Block with { Width = 40, Height = 20 });
        var b = N(Block with { Width = 60, Height = 25 });
        // 父级是普通 Block（非 Grid）：subgrid 回退为 none（隐式单列，逐行堆叠）
        var gInBlock = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid), a, b);
        Run(N(Block with { Width = 200 }, gInBlock));
        Box(a, 0, 0, 40, 20);
        Box(b, 0, 20, 60, 25);

        // 父级是 Flex：同样回退为 none
        var c = N(Block with { Width = 40, Height = 20 });
        var d = N(Block with { Width = 60, Height = 25 });
        var gInFlex = N(G(GridTrackList.Subgrid, GridTrackList.Subgrid), c, d);
        Run(N(Row with { Width = 200 }, gInFlex));
        Box(c, 0, 0, 40, 20);
        Box(d, 0, 20, 60, 25);
    }

    [Fact]
    public void Subgrid_aligns_columns_correctly_in_rtl()
    {
        // RTL 父网格 300 宽：列 0 = 100（物理 200..300），列 1 = 80（物理 120..200），列 2 = 120（物理 0..120）
        // 子网格跨列 1..3（逻辑 0..180 → 物理 120..300）
        var c0 = N(Block with { Height = 20 });
        var c1 = N(Block with { Height = 20 });
        var sub = N(G(cols: GridTrackList.Subgrid) with
        {
            Direction = Direction.Rtl,
            GridColumnStart = 1, GridColumnEnd = 3,
        }, c0, c1);
        var parent = N(G(L(100, 80, 120)) with { Width = 300, Direction = Direction.Rtl }, sub);
        Run(parent);

        Box(sub, 120, 0, 180, 20);
        // c0 在子网格内相对 x = 80（绝对 120 + 80 = 200..300），c1 在子网格内相对 x = 0（绝对 120..200）
        Box(c0, 80, 0, 100, 20);
        Box(c1, 0, 0, 80, 20);
    }
}
