using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

public sealed class SingleLeafRoundingTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Single_precision_snap_preserves_half_pixel_boundaries(float scale)
    {
        foreach (int pixel in new[] { -1_024_000, -1024, -15, -1, 0, 1, 15, 1024, 1_024_000 })
        {
            float edge = (pixel - 0.5f) / scale;
            foreach (float value in new[] { MathF.BitDecrement(edge), edge, MathF.BitIncrement(edge),
                                          edge - 0.001f, edge + 0.001f, edge - 0.25f, edge + 0.25f })
            {
                float d = value * scale + 0.5f;
                float expected = MatrixExtensions.IsNearInteger(d, out float rounded) ? rounded : (float)Math.Floor(d);
                Assert.Equal(BitConverter.SingleToInt32Bits(expected),
                    BitConverter.SingleToInt32Bits(LayoutEngine.DevicePixel(value, scale)));
            }
        }
    }

    static (LayoutNode Root, LayoutNode Parent, LayoutNode Leaf) Tree(float scale)
    {
        var leaf = N(Block with { Width = 21.25f, Height = 12.125f });
        var cell = N(Row with { Width = 40, Height = 20, AlignItems = AlignItems.Center, JustifyContent = JustifyContent.Center }, leaf);
        var root = N(Row with { Height = 24 }, N(Block with { Width = 3.25f }), cell);
        Run(root, 100, 50);
        LayoutEngine.RoundToPixels(root, scale);
        return (root, cell, leaf);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(1.25f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void Width_only_rounding_matches_all_edges_and_dirty_flags(float scale)
    {
        var (root, parent, leaf) = Tree(scale);
        var (otherRoot, otherParent, otherLeaf) = Tree(scale);
        foreach (float width in new[] { 11.5f, 11.50001f, 11.5f, 0f, 39.875f, 21.25f })
        {
            leaf._w = otherLeaf._w = width;
            leaf._x = otherLeaf._x = (40 - width) / 2;
            parent.NoteSingleLeafWidthChange(leaf);
            Assert.True(parent.SingleLeafWidthChanged);
            otherLeaf._subtreeNeedsRound = otherParent._subtreeNeedsRound = true;
            root._subtreeNeedsRound = otherRoot._subtreeNeedsRound = true;
            LayoutEngine.RoundToPixels(root, scale);
            LayoutEngine.RoundToPixels(otherRoot, scale);
            Assert.False(parent.SingleLeafWidthChanged);
            Assert.False(root.SubtreeNeedsRound || parent.SubtreeNeedsRound || leaf.SubtreeNeedsRound);
            Assert.Equal(otherLeaf.SnappedBorderBox, leaf.SnappedBorderBox);
            Assert.Equal(otherLeaf._roundAbsX, leaf._roundAbsX);
            Assert.Equal(otherLeaf.GeometryDirty, leaf.GeometryDirty);
            Assert.Equal(otherParent.GeometryDirty, parent.GeometryDirty);
            Assert.Equal(otherRoot.GeometryDirty, root.GeometryDirty);
        }
        LayoutEngine.RoundToPixels(root, scale);
        Assert.False(leaf.GeometryDirty || parent.GeometryDirty || root.GeometryDirty);
    }

    [Fact]
    public void Rescale_reposition_and_structural_change_do_not_use_stale_rounded_edges()
    {
        var (root, parent, leaf) = Tree(1);
        var (otherRoot, otherParent, otherLeaf) = Tree(1);
        foreach (float scale in new[] { 1.5f, 1.5f, 1f })
        {
            leaf._w = otherLeaf._w += 1.25f;
            parent.NoteSingleLeafWidthChange(leaf);
            parent._y = otherParent._y += 0.5f;
            root._subtreeNeedsRound = otherRoot._subtreeNeedsRound = true;
            otherLeaf._subtreeNeedsRound = otherParent._subtreeNeedsRound = true;
            LayoutEngine.RoundToPixels(root, scale);
            LayoutEngine.RoundToPixels(otherRoot, scale);
            Assert.Equal(otherLeaf.SnappedBorderBox, leaf.SnappedBorderBox);
            Assert.Equal(otherParent.SnappedBorderBox, parent.SnappedBorderBox);
        }
        parent.NoteSingleLeafWidthChange(leaf);
        parent.ClearChildren();
        Assert.False(parent.SingleLeafWidthChanged);
        LayoutEngine.RoundToPixels(root, 1);
    }
}
