using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Scene.UnitTests;

public class LayerTreeBuilderTests
{
    static readonly Color Red = Color.FromRgb(255, 0, 0);
    static readonly Color Blue = Color.FromRgb(0, 0, 255);

    static LayerDescription Child(long id, DisplayList content, CompositorProps? props = null) =>
        LayerDescription.CreateContent(new LayerId(id), new Rect(0, 0, 10, 10), content,
            props ?? CompositorProps.Identity);

    [Fact]
    public void Unchanged_subtrees_are_reused_by_reference()
    {
        var builder = new LayerTreeBuilder();
        var child = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Red));
        var description = LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new[] { child });

        var first = builder.Build(description);
        var second = builder.Build(description);

        Assert.Same(first.Root, second.Root);
        Assert.Same(first.Root.Children[0], second.Root.Children[0]);
        Assert.Empty(second.Diagnostics);
    }

    [Fact]
    public void Property_change_rebuilds_the_layer_but_not_its_unchanged_children()
    {
        var builder = new LayerTreeBuilder();
        var childA = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Red));
        var childB = Child(3, TestScene.Fill(new Rect(0, 0, 10, 10), Blue));
        var firstDescription = LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new[] { childA, childB });
        var first = builder.Build(firstDescription);

        var secondDescription = LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            props: CompositorProps.Identity.WithOpacity(0.5f),
            children: new[] { childA, childB });
        var second = builder.Build(secondDescription);

        Assert.NotSame(first.Root, second.Root);
        Assert.Same(first.Root.Children[0], second.Root.Children[0]);
        Assert.Same(first.Root.Children[1], second.Root.Children[1]);
        Assert.Equal(0.5f, second.Root.Props.Opacity);
    }

    [Fact]
    public void Content_change_only_rebuilds_the_changed_branch()
    {
        var builder = new LayerTreeBuilder();
        var childA = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Red));
        var childB = Child(3, TestScene.Fill(new Rect(0, 0, 10, 10), Blue));
        var first = builder.Build(LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new[] { childA, childB }));

        var changed = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Color.FromRgb(0, 255, 0)));
        var second = builder.Build(LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new[] { changed, childB }));

        Assert.NotSame(first.Root, second.Root);
        Assert.NotSame(first.Root.Children[0], second.Root.Children[0]);
        Assert.Same(first.Root.Children[1], second.Root.Children[1]);
    }

    [Fact]
    public void Budget_merges_the_oldest_children_back_into_the_parent()
    {
        var builder = new LayerTreeBuilder(new LayerBudget(maxLayers: 6));
        var children = new LayerDescription[5];
        for (int i = 0; i < children.Length; i++)
            children[i] = Child(10 + i, TestScene.Fill(new Rect(0, 0, 10, 10), Red));

        var firstDescription = LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty, children: children);
        var first = builder.Build(firstDescription);
        Assert.Equal(6, first.LayerCount);
        Assert.Empty(first.Diagnostics);

        var withExtra = new LayerDescription[6];
        Array.Copy(children, withExtra, 5);
        withExtra[5] = Child(20, TestScene.Fill(new Rect(0, 0, 10, 10), Blue));
        var second = builder.Build(LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty, children: withExtra));

        Assert.True(second.LayerCount <= 6, $"layer count {second.LayerCount}");
        Assert.Empty(second.Root.Children);

        var merge = second.Diagnostics.Single(d => d.Kind == LayerBuildDiagnosticKind.LayerMerged);
        Assert.Equal(new LayerId(10), merge.Id); // 年龄相同，按最小 ID 选择最久未变化的层
        Assert.Contains("合并", merge.Message);
        Assert.Contains(second.Diagnostics, d => d.Kind == LayerBuildDiagnosticKind.BudgetExceeded);
    }

    [Fact]
    public void Texture_budget_also_triggers_degradation()
    {
        var builder = new LayerTreeBuilder(new LayerBudget(maxLayers: int.MaxValue, maxTextureBytes: 40100));
        var child = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Red));
        var result = builder.Build(LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty, children: new[] { child }));

        Assert.Equal(1, result.LayerCount);
        Assert.Contains(result.Diagnostics, d => d.Kind == LayerBuildDiagnosticKind.LayerMerged);
        Assert.True(result.EstimatedTextureBytes <= 40100, result.EstimatedTextureBytes.ToString());
    }

    [Fact]
    public void Layer_count_and_texture_estimate_cover_the_whole_tree()
    {
        var builder = new LayerTreeBuilder();
        var child = Child(2, TestScene.Fill(new Rect(0, 0, 10, 10), Red));
        var result = builder.Build(LayerDescription.CreateContent(
            new LayerId(1), new Rect(0, 0, 20, 10), DisplayList.Empty, children: new[] { child }), scale: 2);

        Assert.Equal(2, result.LayerCount);
        // 根 20×10、子 10×10；scale 2 → (40×20 + 20×20) × 4 字节
        Assert.Equal((40 * 20 + 20 * 20) * 4, result.EstimatedTextureBytes);
    }
}
