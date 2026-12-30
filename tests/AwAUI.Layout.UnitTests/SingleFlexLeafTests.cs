using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

public class SingleFlexLeafTests
{
    sealed class Label : LayoutMeasure
    {
        public float Width = 23.125f;
        public float Height = 12.375f;
        public float Baseline = 9.25f;

        public override bool SupportsFastWidthMeasure => true;
        public override float MeasureWidth(LayoutNode node, AvailableSpace width) => Width;
        public override Size Measure(LayoutNode node, in MeasureConstraints constraints) =>
            new(constraints.Width.IsDefinite ? Math.Min(constraints.Width.Value, Width) : Width, Height);
        public override float GetBaseline(LayoutNode node, Size contentSize) => Baseline;
    }

    static (LayoutEngine Engine, LayoutNode Root, LayoutNode Leaf) Create(Label label, float scale, JustifyContent justify)
    {
        var leaf = new LayoutNode { Measure = label };
        var cell = N(Row with { Width = 40, Height = 20, FlexShrink = 0, AlignItems = AlignItems.Center, JustifyContent = justify }, leaf);
        var root = N(Row with { Height = 20 }, N(Block with { Width = 3.25f }), cell);
        var engine = new LayoutEngine { RecordUsedTracks = false };
        engine.Compute(root, new Size(100, 50));
        LayoutEngine.RoundToPixels(root, scale);
        return (engine, root, leaf);
    }

    [Theory]
    [InlineData(1f, JustifyContent.Center)]
    [InlineData(1.5f, JustifyContent.FlexEnd)]
    [InlineData(2f, JustifyContent.FlexStart)]
    public void Repeated_width_changes_match_cold_layout_and_refresh_all_queries(float scale, JustifyContent justify)
    {
        var label = new Label();
        var (engine, root, leaf) = Create(label, scale, justify);
        foreach (float width in new[] { 32.4453125f, 18.5f, 2f, 39.375f, 23.125f })
        {
            label.Width = width;
            long before = engine.AlgorithmRuns;
            Assert.False(engine.TryKeepCleanLeaf(leaf));
            Assert.True(engine.TryRelayoutCleanParent(leaf));
            Assert.Equal(before, engine.AlgorithmRuns);
            Assert.True(root.SubtreeNeedsRound);
            Assert.False(root.IsDirty);
            LayoutEngine.RoundToPixels(root, scale);
            var (_, _, expected) = Create(label, scale, justify);
            Assert.Equal(expected.BorderBox, leaf.BorderBox);
            Assert.Equal(expected.SnappedBorderBox, leaf.SnappedBorderBox);
            Assert.Equal(expected.ScrollSize, leaf.ScrollSize);
            Assert.Equal(expected.Parent!.Baseline, leaf.Parent!.Baseline);
            Assert.True(expected._finalInput.SameAs(leaf._finalInput));
            Assert.Equal(expected._cacheCount, leaf._cacheCount);
            for (int i = 0; i < expected._cacheCount; i++)
            {
                Assert.True(expected._cache![i].Input.SameAs(leaf._cache![i].Input));
                Assert.Equal(expected._cache[i].Width, leaf._cache[i].Width);
                Assert.Equal(expected._cache[i].Height, leaf._cache[i].Height);
            }
            Assert.True(engine.TryKeepCleanLeaf(leaf));
        }
    }

    [Fact]
    public void Validated_single_child_styles_expire_on_replacement_and_in_place_updates()
    {
        var label = new Label();
        var (engine, root, leaf) = Create(label, 1, JustifyContent.Center);
        var cell = leaf.Parent!;
        var original = cell.Style;
        label.Width = 26;
        Assert.True(engine.TryRelayoutSingleFlexLeaf(leaf));
        LayoutEngine.RoundToPixels(root, 1);

        // 尺寸恰好不变时，新增的 min-width 也必须使已经验证的父样式失效。
        LayoutStyle? owned = null;
        Assert.True(cell.SetDynamicBox(ref owned, 40, 20, 40, Dimension.Auto, Dimension.Auto,
            Dimension.Auto, original.Inset, markDirty: false));
        label.Width = 18;
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
        Assert.Equal(26f, leaf.Width);

        cell.Style = original;
        engine.Compute(root, new Size(100, 50));
        Assert.True(engine.TryRelayoutSingleFlexLeaf(leaf));
        LayoutEngine.RoundToPixels(root, 1);
        leaf.Style = leaf.Style with { Margin = new Edges<LengthPercentageAuto>(LengthPercentageAuto.Auto) };
        engine.Compute(root, new Size(100, 50));
        label.Width = 24;
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
    }

    [Fact]
    public void Coincidental_intrinsic_width_does_not_override_explicit_or_dependent_constraints()
    {
        var zeroPercent = new Edges<LengthPercentage>(LengthPercentage.Percent(0));
        var label = new Label();
        var style = Row with { Width = 40, Height = 20, AlignItems = AlignItems.Center, JustifyContent = JustifyContent.Center };
        LayoutStyle[] constrained =
        [
            Block with { Width = label.Width }, Block with { MinWidth = label.Width }, Block with { MaxWidth = label.Width },
            Block with { Height = label.Height }, Block with { MinHeight = label.Height }, Block with { MaxHeight = label.Height },
            Block with { AspectRatio = label.Width / label.Height }, Block with { Padding = zeroPercent },
            Block with { Margin = new Edges<LengthPercentageAuto>(LengthPercentageAuto.Auto) },
            Block with { AlignSelf = AlignSelf.Baseline }, Block with { FlexGrow = 1 }, Block with { FlexBasis = label.Width },
        ];
        foreach (var child in constrained) Check(style, child);
        Check(style with { Padding = zeroPercent }, Block);
        Check(style with { OverflowX = Overflow.Hidden }, Block);
        Check(style with { OverflowY = Overflow.Scroll }, Block);
        Check(style with { AlignItems = AlignItems.Stretch }, Block);
        Check(style with { AlignItems = AlignItems.Baseline }, Block);
        Check(style with { FlexWrap = FlexWrap.Wrap }, Block);
        Check(style with { Direction = Direction.Rtl }, Block);
        Check(style with { Width = Dimension.Percent(40) }, Block);

        void Check(LayoutStyle parent, LayoutStyle child)
        {
            var measure = new Label();
            var leaf = new LayoutNode(child) { Measure = measure };
            var root = N(Row with { Height = 20 }, N(parent, leaf));
            var engine = new LayoutEngine { RecordUsedTracks = false };
            engine.Compute(root, new Size(100, 50));
            var original = leaf.BorderBox;
            measure.Width -= 4;
            Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
            Assert.Equal(original, leaf.BorderBox);
        }
    }

    [Fact]
    public void Overflow_height_baseline_and_style_changes_leave_previous_layout_intact_for_fallback()
    {
        var label = new Label();
        var (engine, root, leaf) = Create(label, 1, JustifyContent.Center);
        var old = leaf.BorderBox;
        var final = leaf._finalInput;
        label.Width = 42;
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
        label.Width = 20;
        label.Height++;
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
        label.Height--;
        label.Baseline++;
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
        Assert.Equal(old, leaf.BorderBox);
        Assert.True(final.SameAs(leaf._finalInput));
        Assert.False(root.SubtreeNeedsRound);
        label.Baseline--;
        leaf.Style = leaf.Style with { FlexGrow = 1 };
        Assert.False(engine.TryRelayoutSingleFlexLeaf(leaf));
        engine.Compute(root, new Size(100, 50));
        Assert.Equal(40, leaf.Width);
    }
}
