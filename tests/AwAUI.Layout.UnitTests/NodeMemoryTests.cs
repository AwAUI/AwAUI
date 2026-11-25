using static AwAUI.Layout.UnitTests.T;

namespace AwAUI.Layout.UnitTests;

/// <summary>
/// 布局节点的常驻内存：只有部分节点用到的状态（绝对定位的静态位置、网格包含块、表格单元格、轨道）放在按需分配的附加对象里，
/// 测量缓存从 <see cref="LayoutNode.InitialCacheSize"/> 个槽起按需扩到 <see cref="LayoutNode.CacheSize"/>。结果与原来相同。
/// </summary>
public class NodeMemoryTests
{
    static LayoutNodeExtra? Extra(LayoutNode n) =>
        (LayoutNodeExtra?)typeof(LayoutNode).GetField("_extra", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(n);

    [Fact]
    public void Ordinary_nodes_allocate_no_extra_state()
    {
        var a = Text("hello world");
        var b = N(Block with { Height = 20 });
        var root = N(Block with { Width = 300 }, a, b);
        Run(root);
        Assert.Null(Extra(a));
        Assert.Null(Extra(b));
        Assert.Null(Extra(root));
        // 默认值照常读出
        Assert.Equal(0, a._staticX);
        Assert.Null(a._gridCbOwner);
        Assert.False(a._hasCollapsedBorder);
        Assert.Null(a.UsedTracksX);
        // 写入默认值不分配
        a._staticX = 0;
        a._cellShift = 0;
        a._tableCellClipped = false;
        a._usedTracksY = null;
        a.ClearUsedTracks();
        Assert.Null(Extra(a));
    }

    [Fact]
    public void Absolutely_positioned_children_keep_their_static_position()
    {
        var abs = N(Block with { Position = Position.Absolute, Width = 10, Height = 10 });
        var before = N(Block with { Height = 25 });
        var root = N(Block with { Width = 300, Position = Position.Relative, Padding = new Edges<LengthPercentage>(5) }, before, abs);
        Run(root);
        Assert.NotNull(Extra(abs));
        Eq(5, abs._staticX);
        Eq(30, abs._staticY);
        Box(abs, 5, 30, 10, 10);
        // 负零按值保存（写入 +0 才视为默认值）
        before._staticX = -0f;
        Assert.NotNull(Extra(before));
        Assert.True(float.IsNegative(before._staticX));
    }

    [Fact]
    public void Measure_cache_starts_small_and_grows_when_more_keys_are_needed()
    {
        var leaf = Text("aa bbb cccc");
        var row = N(Row with { Width = 400 }, N(Block with { FlexGrow = 1 }, leaf));
        var engine = Run(row);
        Assert.NotNull(leaf._cache);
        Assert.True(leaf._cache!.Length <= LayoutNode.InitialCacheSize);

        // 在多种可用宽度下测量同一节点：槽数扩到 CacheSize，命中仍然有效
        var input = new LayoutInput { KnownWidth = float.NaN, KnownHeight = float.NaN, ParentWidth = float.NaN, ParentHeight = float.NaN, Mode = RunMode.ComputeSize };
        for (int i = 0; i < LayoutNode.CacheSize + 2; i++)
        {
            var k = input;
            k.KnownWidth = 50 + i;
            leaf.StoreCache(k, new LayoutOutput(50 + i, 20, float.NaN));
        }
        Assert.Equal(LayoutNode.CacheSize, leaf._cache!.Length);
        var probe = input;
        probe.KnownWidth = 50 + LayoutNode.CacheSize + 1;
        Assert.True(leaf.TryGetCached(probe, out var hit));
        Eq(50 + LayoutNode.CacheSize + 1, hit.Width);
        GC.KeepAlive(engine);
    }
}
