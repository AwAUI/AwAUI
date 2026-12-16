using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Scene.UnitTests;

public class SceneDiffTests
{
    static readonly Color Red = Color.FromRgb(255, 0, 0);
    static readonly Color Blue = Color.FromRgb(0, 0, 255);

    static SceneFrame Frame(long frameId, LayerNode root, int width = 100, int height = 100, double scale = 1) =>
        new(frameId, new PixelSize(width, height), scale, root);

    static ContentLayer Root(params LayerNode[] children) =>
        new(new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty, children: children);

    static ContentLayer Child(long id, CompositorProps? props = null, DisplayList? content = null) =>
        new(new LayerId(id), new Rect(10, 10, 20, 20),
            content ?? TestScene.Fill(new Rect(0, 0, 20, 20), Red),
            props ?? CompositorProps.Identity);

    [Fact]
    public void Property_change_damages_both_the_old_and_the_new_position()
    {
        var content = TestScene.Fill(new Rect(0, 0, 20, 20), Red);
        var previous = Frame(1, Root(Child(2, content: content)));
        var moved = Child(2, CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(5, 7)), content);
        var current = Frame(2, Root(moved));

        var diff = SceneDiff.Compare(previous, current);

        Assert.Contains(new LayerId(2), diff.PropertyChanged);
        Assert.DoesNotContain(new LayerId(2), diff.ContentChanged);
        Assert.Contains(new PixelRect(10, 10, 20, 20), diff.Damage.Rects);
        Assert.Contains(new PixelRect(15, 17, 20, 20), diff.Damage.Rects);
    }

    [Fact]
    public void Content_change_is_classified_and_damages_the_layer()
    {
        var previous = Frame(1, Root(Child(2)));
        var current = Frame(2, Root(Child(2, content: TestScene.Fill(new Rect(0, 0, 20, 20), Blue))));

        var diff = SceneDiff.Compare(previous, current);

        Assert.Contains(new LayerId(2), diff.ContentChanged);
        Assert.DoesNotContain(new LayerId(2), diff.PropertyChanged);
        Assert.Contains(new PixelRect(10, 10, 20, 20), diff.Damage.Rects);
    }

    [Fact]
    public void Ancestor_scroll_offset_moves_descendant_damage_to_both_positions()
    {
        // 子层在两帧之间是同一个对象（结构共享，自身内容与属性都没变），只有祖先 ScrollLayer 的滚动偏移变化。
        // 因此子层的旧 / 新设备位置只能由「祖先变化导致的后代移动」产生；同时祖先自身的属性变化也要计入损伤。
        var red = TestScene.Fill(new Rect(0, 0, 20, 20), Red);
        var child = new ContentLayer(new LayerId(2), new Rect(50, 10, 20, 20), red);
        var clip = new RoundRect(new Rect(0, 0, 100, 100), 0f);

        var first = Frame(1, new ContentLayer(new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new LayerNode[]
            {
                new ScrollLayer(new LayerId(3), new Rect(0, 0, 20, 20), new Size(100, 200),
                    CompositorProps.Identity.WithScrollOffset(new Point(-5, 0)), clip, children: new[] { child }),
            }));
        var second = Frame(2, new ContentLayer(new LayerId(1), new Rect(0, 0, 100, 100), DisplayList.Empty,
            children: new LayerNode[]
            {
                new ScrollLayer(new LayerId(3), new Rect(0, 0, 20, 20), new Size(100, 200),
                    CompositorProps.Identity.WithScrollOffset(new Point(-10, 0)), clip, children: new[] { child }),
            }));

        var diff = SceneDiff.Compare(first, second);

        // 祖先自身的属性变化损伤（5,0 与 10,0）——删除祖先损伤贡献时本断言失败。
        Assert.Contains(new LayerId(3), diff.PropertyChanged);
        Assert.Contains(new PixelRect(5, 0, 20, 20), diff.Damage.Rects);
        Assert.Contains(new PixelRect(10, 0, 20, 20), diff.Damage.Rects);

        // 结构共享的子层没有内容变化，但它被祖先滚到了新位置：旧、新设备位置都必须受损。
        // 删除「共享后代随祖先移动」的损伤时本断言失败。
        Assert.DoesNotContain(new LayerId(2), diff.ContentChanged);
        Assert.Contains(new PixelRect(55, 10, 20, 20), diff.Damage.Rects);
        Assert.Contains(new PixelRect(60, 10, 20, 20), diff.Damage.Rects);
    }

    [Fact]
    public void Shared_descendant_is_damaged_at_old_and_new_positions_when_ancestor_transform_changes()
    {
        // 复现评审场景：父层 Bounds 不含子层，父层变换变化、子层结构共享，子层的旧 / 新位置都必须受损。
        var red = TestScene.Fill(new Rect(0, 0, 10, 10), Red);
        var child = new ContentLayer(new LayerId(3), new Rect(0, 0, 10, 10), red,
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(50, 50)));

        var first = Frame(1, Root(new ContentLayer(new LayerId(2), new Rect(0, 0, 10, 10), DisplayList.Empty,
            CompositorProps.Identity, children: new[] { child })));
        var second = Frame(2, Root(new ContentLayer(new LayerId(2), new Rect(0, 0, 10, 10), DisplayList.Empty,
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(100, 0)), children: new[] { child })));

        var diff = SceneDiff.Compare(first, second);

        Assert.Contains(new LayerId(2), diff.PropertyChanged);
        Assert.DoesNotContain(new LayerId(3), diff.ContentChanged);
        // 父层自身旧 / 新位置。
        Assert.Contains(new PixelRect(0, 0, 10, 10), diff.Damage.Rects);
        Assert.Contains(new PixelRect(100, 0, 10, 10), diff.Damage.Rects);
        // 共享子层的旧 / 新位置（都在父层 Bounds 之外）。
        Assert.Contains(new PixelRect(50, 50, 10, 10), diff.Damage.Rects);
        Assert.Contains(new PixelRect(150, 50, 10, 10), diff.Damage.Rects);
    }

    [Fact]
    public void Removed_and_added_layers_are_classified_with_damage()
    {
        var withChild = Frame(1, Root(Child(2)));
        var withoutChild = Frame(2, Root());

        var removed = SceneDiff.Compare(withChild, withoutChild);
        Assert.Contains(new LayerId(2), removed.Removed);
        Assert.Contains(new PixelRect(10, 10, 20, 20), removed.Damage.Rects);

        var added = SceneDiff.Compare(withoutChild, withChild);
        Assert.Contains(new LayerId(2), added.Added);
        Assert.Contains(new PixelRect(10, 10, 20, 20), added.Damage.Rects);
    }

    [Fact]
    public void Viewport_change_damages_the_whole_target()
    {
        var previous = Frame(1, Root(Child(2)), width: 100, height: 100);
        var current = Frame(2, Root(Child(2)), width: 80, height: 60);

        var diff = SceneDiff.Compare(previous, current);

        Assert.Contains(new PixelRect(0, 0, 80, 60), diff.Damage.Rects);
        Assert.Contains(new PixelRect(0, 0, 100, 100), diff.Damage.Rects);
    }

    [Fact]
    public void Unchanged_frames_have_no_difference()
    {
        var root = Root(Child(2));
        var diff = SceneDiff.Compare(Frame(1, root), Frame(2, root));

        Assert.True(diff.IsEmpty);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.Removed);
        Assert.Empty(diff.PropertyChanged);
        Assert.Empty(diff.ContentChanged);
        Assert.True(diff.Damage.IsEmpty);
    }

    [Fact]
    public void Damage_region_appends_unions_and_coalesces()
    {
        var region = DamageRegion.FromRect(new PixelRect(0, 0, 10, 10))
            .Union(new PixelRect(20, 20, 5, 5));

        Assert.Equal(2, region.Count);
        Assert.Equal(new PixelRect(0, 0, 25, 25), region.Bounds);
        Assert.Equal(100 + 25, region.Area);
        Assert.Equal(2, region.Coalesce().Count);

        var joined = region.Union(new PixelRect(5, 5, 20, 20)).Coalesce();
        Assert.Equal(1, joined.Count);
        Assert.Equal(new PixelRect(0, 0, 25, 25), joined.Rects[0]);
    }

    [Fact]
    public void Reparented_shared_child_is_matched_by_id_and_damaged_in_both_spaces()
    {
        var child = Child(4);
        static LayerNode Group(long id, int offset, params LayerNode[] children) =>
            new ContentLayer(new LayerId(id), new Rect(0, 0, 5, 5), DisplayList.Empty,
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(offset, 0)), children: children);
        var first = Frame(1, Root(Group(2, 0, child), Group(3, 40)));
        var second = Frame(2, Root(Group(2, 0), Group(3, 40, child)));
        var diff = SceneDiff.Compare(first, second);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.Removed);
        Assert.Equal(new[] { new LayerId(2), new LayerId(3) }, diff.ContentChanged);
        Assert.Contains(new PixelRect(10, 10, 20, 20), diff.Damage.Rects);
        Assert.Contains(new PixelRect(50, 10, 20, 20), diff.Damage.Rects);
    }

    [Fact]
    public void Shared_descendant_damage_tracks_ancestor_clip_and_device_scale()
    {
        var child = Child(2);
        var root = Root(child);
        var clipped = new ContentLayer(new LayerId(1), root.Bounds, DisplayList.Empty,
            clip: new RoundRect(new Rect(0, 0, 15, 40), 0), children: [child]);
        var diff = SceneDiff.Compare(Frame(1, root), Frame(2, clipped));
        Assert.Contains(new PixelRect(10, 10, 5, 20), diff.Damage.Rects);
        Assert.Contains(new PixelRect(10, 10, 20, 20), diff.Damage.Rects);
        var scaled = SceneDiff.Compare(Frame(2, clipped), Frame(3, clipped, scale: 2));
        Assert.Contains(new PixelRect(20, 20, 10, 40), scaled.Damage.Rects);
        Assert.Contains(new PixelRect(0, 0, 100, 100), scaled.Damage.Rects);
    }

    [Fact]
    public void Reordering_after_a_changed_sibling_reports_each_id_once_in_tree_order()
    {
        var a = Child(2);
        var b = Child(3);
        var c = Child(4);
        var first = Frame(1, Root(a, b, c));
        var second = Frame(2, Root(Child(2, content: DisplayList.Empty), c, b));
        var diff = SceneDiff.Compare(first, second);
        Assert.Equal(new[] { new LayerId(1), new LayerId(2) }, diff.ContentChanged);
        Assert.Empty(diff.Added);
        Assert.Empty(diff.Removed);
        Assert.Equal(4, diff.Damage.Count);
    }
}
