using System;
using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <c>display: none</c> 之内的元素不在画面上（保活的页签、折叠的面板）：它们的重绘请求不产生损伤，也不引起重画；
/// 重新显示时画出隐藏期间的最新状态。
/// </summary>
public class HiddenSubtreePaintTests
{
    const string Css = ".pane { width: 200px; height: 100px; } .off { display: none; } .other { width: 50px; height: 50px; background-color: #3366ff; } "
        + ".hot { background-color: #00ff00; color: #ff0000; }";

    sealed class Scene
    {
        public readonly State<bool> Hidden = new(false);
        public readonly State<bool> HotLabel = new(false);
        public readonly State<bool> HotOther = new(false);
        public Color Fill = Color.FromRgb(255, 0, 0);
        public int Paints;
        public readonly Ref<Element> Surface = new();
        public readonly PipelineHarness H;

        public Scene()
        {
            H = new PipelineHarness(new Lambda
            {
                Render = () => new Div
                {
                    Children =
                    [
                        new Div { Id = "other", Class = HotOther.Value ? "other hot" : "other" },
                        new Div
                        {
                            Id = "pane",
                            Class = Hidden.Value ? "pane off" : "pane",
                            Children =
                            [
                                new Div { Id = "label", Class = HotLabel.Value ? "hot" : null, Children = [new Text("status")] },
                                new DrawingSurface(ctx =>
                                {
                                    Paints++;
                                    ctx.DrawingContext.FillRect(ctx.ContentBox, Fill);
                                }) { Ref = Surface, Width = 40, Height = 20 },
                            ],
                        },
                    ],
                },
            }, Css);
            H.Frame();
        }

        public void Invalidate() => ((DrawingSurfaceElement)Surface.Current!).InvalidatePaint();
    }

    [Fact]
    public void Repaint_requests_inside_a_hidden_subtree_do_not_repaint_the_frame()
    {
        var s = new Scene();
        s.Hidden.Value = true;
        s.H.Frame();
        // 隐藏的那一帧：旧位置要重画
        Assert.False(Assert.IsType<Rect>(s.H.Pipeline.LastDamage).IsEmpty);
        long version = s.H.Pipeline.FrameVersion;
        int paints = s.Paints;

        for (int i = 0; i < 3; i++)
        {
            s.Invalidate();
            s.H.Frame();
        }

        Assert.Equal(version, s.H.Pipeline.FrameVersion);
        Assert.Equal(paints, s.Paints);
    }

    [Fact]
    public void Style_changes_inside_a_hidden_subtree_do_not_repaint_the_frame()
    {
        var s = new Scene();
        s.Hidden.Value = true;
        s.H.Frame();
        long version = s.H.Pipeline.FrameVersion;

        s.HotLabel.Value = true;
        s.H.Frame();

        Assert.Equal(version, s.H.Pipeline.FrameVersion);
    }

    [Fact]
    public void A_visible_change_next_to_a_hidden_one_damages_only_the_visible_element()
    {
        var s = new Scene();
        s.Hidden.Value = true;
        s.H.Frame();

        s.Invalidate();
        s.HotOther.Value = true;
        s.H.Frame();

        var damage = Assert.IsType<Rect>(s.H.Pipeline.LastDamage);
        Assert.True(damage.Bottom <= 51 && damage.Right <= 51, damage.ToString());
        ColorAssert.Near(Color.FromRgb(0, 255, 0), s.H.Render().GetPixel(10, 10));
    }

    [Fact]
    public void Showing_the_subtree_again_paints_what_changed_while_it_was_hidden()
    {
        var s = new Scene();
        s.Hidden.Value = true;
        s.H.Frame();
        s.Fill = Color.FromRgb(0, 128, 0);
        s.Invalidate();
        s.HotLabel.Value = true;
        s.H.Frame();
        s.H.Frame();

        s.Hidden.Value = false;
        s.H.Frame();

        var box = s.Surface.Current!.BoundingRect;
        ColorAssert.Near(Color.FromRgb(0, 128, 0), s.H.Render().GetPixel((int)box.Left + 5, (int)box.Top + 5));
        var style = s.H.El("label").ComputedStyle!;
        ColorAssert.Near(Color.FromRgb(255, 0, 0), style.ResolveColor(style.Color));
    }

    [Fact]
    public void A_settled_hidden_subtree_is_not_walked_again_by_later_layouts()
    {
        var hidden = new State<bool>(false);
        var width = new State<int>(50);
        var rows = new State<int>(200);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Children =
                [
                    new Div { Id = "other", Style = $"width: {width.Value}px; height: 10px" },
                    new Div
                    {
                        Id = "pane",
                        Class = hidden.Value ? "off" : null,
                        Children = [.. Rows(rows.Value)],
                    },
                ],
            },
        }, Css);
        h.Frame();
        hidden.Value = true;
        h.Frame();
        Assert.Equal(default, h.El("row0").BoundingRect);

        width.Value = 60;
        h.Frame();
        Assert.Equal(60, h.Box("other").Width);
        Assert.Equal(0, h.Pipeline.LastHideWalkCount);

        // 隐藏期间插入的行：仍然没有盒，重新显示时与其余行一起布局
        rows.Value = 201;
        h.Frame();
        Assert.Equal(default, h.El("row200").BoundingRect);
        hidden.Value = false;
        h.Frame();
        Assert.True(h.Box("row200").Height > 0);
        Assert.Equal(h.Box("row199").Bottom, h.Box("row200").Top);

        // 再次隐藏时重新收起
        hidden.Value = true;
        h.Frame();
        Assert.Equal(default, h.El("row0").BoundingRect);
        Assert.Equal(default, h.El("row200").BoundingRect);
    }

    static Node[] Rows(int count)
    {
        var rows = new Node[count];
        for (int i = 0; i < count; i++) rows[i] = new Div { Key = i, Id = "row" + i, Children = [new Text("row " + i)] };
        return rows;
    }

    [Fact]
    public void An_element_that_was_inline_while_visible_is_hidden_again_with_its_descendants()
    {
        var mode = new State<int>(0);
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Children =
                [
                    new Text("before "),
                    new Div
                    {
                        Id = "pane",
                        Class = mode.Value switch { 0 => "off", 1 => "inline", _ => "off" },
                        Children = [new Div { Id = "inner", Style = "display: inline-block; width: 20px; height: 10px" }],
                    },
                ],
            },
        }, Css + " .inline { display: inline; }");
        h.Frame();
        Assert.Equal(default, h.El("inner").BoundingRect);
        mode.Value = 1;
        h.Frame();
        Assert.True(h.Box("inner").Width > 0);
        mode.Value = 2;
        h.Frame();
        Assert.Equal(default, h.El("inner").BoundingRect);
    }

    [Fact]
    public void Several_small_changes_far_apart_stay_separate_damage_rects()
    {
        // 六处互不相干的小变化：超过分解上限时合并最近的几处，而不是退回整个窗口的包围盒
        var on = new State<bool>(false);
        (int X, int Y)[] at = [(0, 0), (0, 20), (380, 0), (380, 20), (0, 280), (380, 280)];
        var h = new PipelineHarness(new Lambda
        {
            Render = () => new Div
            {
                Style = "position: relative; width: 400px; height: 300px",
                Children = [.. Array.ConvertAll(at, p => (Node)new Div
                {
                    Class = on.Value ? "hot" : null,
                    Style = $"position: absolute; left: {p.X}px; top: {p.Y}px; width: 10px; height: 10px",
                })],
            },
        }, Css);
        h.Frame();
        on.Value = true;
        h.Frame();

        var rects = h.Pipeline.LastDamageRects;
        Assert.NotNull(rects);
        Assert.InRange(rects.Count, 2, 4);
        float area = 0;
        foreach (var r in rects) area += r.Width * r.Height;
        Assert.True(area < 400 * 300 * 0.05f, $"重画面积 {area}：{string.Join(" ", rects)}");
        foreach (var (x, y) in at) Assert.Contains(rects, r => r.Contains(new Point(x + 5, y + 5)));
    }
}
