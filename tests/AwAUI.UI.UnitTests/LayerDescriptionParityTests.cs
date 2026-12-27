using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render;
using AwAUI.Scene;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// P0-1 第一期验收：<see cref="RenderPipeline.LayerDescriptionTree"/> 产出的层树经
/// <see cref="LayerTreeBuilder"/> → <see cref="SceneFlattener"/> 压平后用软件后端渲染，
/// 必须与现有整帧 DisplayList 的渲染<b>逐字节一致</b>（容差 0）。
/// <para>
/// 每个场景一个 <c>[Fact]</c>：正常块、变换（旋转 + 缩放）、不透明度、嵌套滚动容器（带偏移）、
/// 圆角溢出裁剪、阴影，以及裸文本、z-index 层叠（正/负 z）、滚动容器内的变换后代、clip-path。
/// 失败时输出像素差统计。
/// 另有一组结构测试，断言层树里确实出现了预期的层类型与原因，防止「全部塞进根层」的假实现。
/// </para>
/// </summary>
public class LayerDescriptionParityTests
{
    // ---------------------------------------------------------------- 逐像素对照

    [Fact]
    public void Normal_blocks_render_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 140px; height: 70px; background-color: #ff0000" },
                new Div { Style = "width: 90px; height: 40px; margin-left: 12px; background-color: #00ff00" },
                new Div { Style = "width: 60px; height: 30px; margin-left: 24px; background-color: #0000ff" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Transformed_element_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 120px; height: 100px; background-color: #ff8800" },
                new Div
                {
                    Style = "width: 80px; height: 60px; margin: 10px; background-color: #2266cc;"
                          + " transform: rotate(20deg) scale(1.3); transform-origin: 40px 30px;",
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 180);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Opacity_below_one_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 120px; height: 80px; background-color: #ff0000" },
                new Div { Style = "width: 100px; height: 70px; margin: 12px; background-color: #00aa44; opacity: 0.45" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Nested_scroll_containers_render_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "outer",
                    Style = "width: 160px; height: 110px; overflow: auto; scrollbar-width: none; background-color: #eeeeee;",
                    Children =
                    [
                        new Div
                        {
                            Id = "inner",
                            Style = "width: 130px; height: 60px; overflow: auto; scrollbar-width: none; background-color: #ddeeff;",
                            Children =
                            [
                                new Div { Style = "height: 50px; background-color: #ff3300" },
                                new Div { Style = "height: 50px; background-color: #33ff00" },
                                new Div { Style = "height: 50px; background-color: #0033ff" },
                            ],
                        },
                        new Div { Style = "height: 40px; background-color: #ffcc00" },
                        new Div { Style = "height: 40px; background-color: #cc00ff" },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 170);
        h.Frame();
        h.Root.RootElement.ById("outer").ScrollController.JumpTo(0, 35);
        h.Root.RootElement.ById("inner").ScrollController.JumpTo(0, 20);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Rounded_overflow_clip_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 120px; height: 80px; margin: 16px; overflow: hidden; border-radius: 18px; background-color: #4488ff;",
                    Children =
                    [
                        new Div { Style = "width: 220px; height: 200px; background-color: #ff8800" },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Box_shadow_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 90px; height: 60px; margin: 30px; background-color: #ff0000; box-shadow: 4px 4px 8px #00000080" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Bare_text_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "font-size: 16px", Children = ["AB"] },
            ],
        }, ":root { background-color: #ffffff; color: #000000; }", width: 200, height: 120);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Zindex_siblings_paint_in_z_order_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "position: relative; z-index: 2; width: 90px; height: 60px; margin-left: 20px; background-color: #ff0000" },
                new Div { Style = "position: relative; z-index: 1; width: 90px; height: 60px; margin-left: 50px; margin-top: -40px; background-color: #0000ff" },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 140);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Negative_zindex_absolute_child_paints_below_normal_flow_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "height: 50px; background-color: #ffffff" },
                new Div { Style = "position: absolute; z-index: -1; left: 10px; top: 10px; width: 100px; height: 80px; background-color: #ff0000" },
                new Div { Style = "height: 50px; background-color: #00cc44" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 140);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Transformed_descendant_inside_scrolled_container_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "scroll",
                    Style = "width: 140px; height: 100px; overflow: auto; scrollbar-width: none; background-color: #eeeeee;",
                    Children =
                    [
                        new Div { Style = "height: 60px; background-color: #dddddd" },
                        new Div
                        {
                            Style = "width: 80px; height: 60px; background-color: #2266cc;"
                                  + " transform: rotate(20deg) scale(1.2); transform-origin: 40px 30px;",
                        },
                        new Div { Style = "height: 60px; background-color: #ffcc00" },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();
        h.Root.RootElement.ById("scroll").ScrollController.JumpTo(0, 30);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Clip_path_renders_identically_through_layer_tree()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 120px; height: 80px; margin: 16px; background-color: #4488ff; clip-path: circle(50%);" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Clip_path_subtree_paints_children_in_z_order_through_layer_tree()
    {
        // clip-path 内联录制必须复刻层叠上下文的「负 z → 常规流 → z 0 / auto → 正 z」分组：
        // 两个 z-index 定位兄弟在文档顺序里是红（z:2）在前、蓝（z:1）在后，绘制时蓝先红后。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 140px; height: 100px; margin: 10px; clip-path: circle(50%); background-color: #ffffff;",
                    Children =
                    [
                        new Div { Style = "position: relative; z-index: 2; width: 90px; height: 70px; background-color: #ff0000" },
                        new Div { Style = "position: relative; z-index: 1; width: 90px; height: 70px; margin-left: 40px; margin-top: -40px; background-color: #0000ff" },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Clip_path_on_scroll_container_clips_through_layer_tree()
    {
        // clip-path 加在滚动容器本身：不能提升为 ScrollLayer（它没有 clip-path 字段），
        // 整棵子树内联录制，并保留滚动视口的裁剪。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 120px; height: 90px; margin: 10px; overflow: hidden; clip-path: circle(50%); background-color: #eeeeee;",
                    Children = [new Div { Style = "width: 220px; height: 160px; background-color: #ff8800" }],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Clip_path_on_scrolled_container_compensates_offset_through_layer_tree()
    {
        // clip-path 滚动容器内联录制后，自己已施加的滚动偏移（布局已烘焙进几何）必须保留。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 120px; height: 90px; margin: 10px; overflow: auto; scrollbar-width: none;"
                          + " clip-path: circle(50%); background-color: #eeeeee;",
                    Children =
                    [
                        new Div { Style = "height: 60px; background-color: #ff3300" },
                        new Div { Style = "height: 60px; background-color: #33cc33" },
                        new Div { Style = "height: 60px; background-color: #0033ff" },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();
        h.Root.RootElement.ById("clip").ScrollController.JumpTo(0, 30);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Clip_path_descendant_transform_compensates_ancestor_scroll_through_layer_tree()
    {
        // 滚动容器的 clip-path 子树内联录制：带变换的后代必须像提升为层的元素一样补偿祖先滚动平移。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "scroll",
                    Style = "width: 140px; height: 100px; overflow: auto; scrollbar-width: none; background-color: #eeeeee;",
                    Children =
                    [
                        new Div { Style = "height: 40px; background-color: #dddddd" },
                        new Div
                        {
                            Id = "clip",
                            Style = "width: 90px; height: 70px; background-color: #4488ff; clip-path: circle(50%);",
                            Children =
                            [
                                new Div
                                {
                                    Style = "width: 60px; height: 40px; background-color: #2266cc;"
                                          + " transform: rotate(25deg) scale(1.2); transform-origin: 30px 20px;",
                                },
                            ],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();
        h.Root.RootElement.ById("scroll").ScrollController.JumpTo(0, 25);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Non_scroll_clip_overflow_container_clips_through_layer_tree()
    {
        // overflow: clip 在非滚动容器上：ScrollAxes 为 0，但仍要裁剪溢出内容。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip; background-color: #eeeeee;",
                    Children = [new Div { Style = "width: 250px; height: 250px; background-color: #ff8800" }],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 180, height: 160);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void Non_scroll_clip_container_keeps_positioned_descendant_inside_its_clip()
    {
        // 回归（A）：非滚动 overflow:clip 容器提升为裁剪层后，必须同时是层叠项的收集边界。
        // 否则定位后代会被外层上下文再收集一次：同一个内容层出现两次，外层副本还拿不到裁剪。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip; background-color: #eeeeee;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: relative; z-index: 1; left: 60px; top: 60px; width: 80px; height: 80px;"
                                  + " background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 180, height: 160);
        h.Frame();

        AssertParity(h);

        // 定位后代只应产出一个层（外层一次 + 层内一次是修复前的双重收集）。
        Assert.Equal(1, CountLayersWithId(h.Pipeline.LayerDescriptionTree!, h.El("pop").UniqueId));

        using var bitmap = RenderFlattened(h);
        // 容器裁剪之外（x > 110）保持根背景，后代不能覆盖。
        ColorAssert.Near(Color.White, bitmap.GetPixel(130, 130), 0.02f);
        // 裁剪范围内的重叠区域是后代的橙色。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(90, 90), 0.02f);
    }

    [Fact]
    public void Non_scroll_clip_container_does_not_double_composite_translucent_descendant()
    {
        // 回归（A）变体：半透明后代不能因为「层内 + 外层」两次绘制而双重合成。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip; background-color: #eeeeee;",
                    Children =
                    [
                        new Div
                        {
                            Id = "fade",
                            Style = "width: 80px; height: 80px; margin-left: 60px; margin-top: 60px;"
                                  + " background-color: #ff8800; opacity: 0.5;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 180, height: 160);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountLayersWithId(h.Pipeline.LayerDescriptionTree!, h.El("fade").UniqueId));

        using var bitmap = RenderFlattened(h);
        // 单次 0.5 不透明度橙覆盖 #eeeeee：两次合成会更接近橙色（G、B 明显更低）。
        ColorAssert.Near(new Color(0.9667f, 0.7333f, 0.4667f), bitmap.GetPixel(90, 90), 0.02f);
        ColorAssert.Near(Color.White, bitmap.GetPixel(130, 130), 0.02f);
    }

    [Fact]
    public void Fixed_descendant_of_non_scroll_clip_container_escapes_its_clip()
    {
        // 回归（A）：position:fixed 不受任何祖先裁剪（整帧 ApplyClipChain 遇到 fixed 立即停止）。
        // 层树不能把这个逃逸后代收进 overflow:clip 裁剪层。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 60px; height: 60px; margin: 10px; overflow: clip;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: fixed; left: 120px; top: 20px; width: 60px; height: 60px; background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountLayersWithId(h.Pipeline.LayerDescriptionTree!, h.El("pop").UniqueId));
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));

        using var bitmap = RenderFlattened(h);
        // fixed 后代整块画在容器（10..70）之外，不能被裁剪。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(150, 50), 0.02f);
        ColorAssert.Near(Color.White, bitmap.GetPixel(40, 50), 0.02f);
    }

    [Fact]
    public void Absolute_descendant_with_containing_block_above_clip_container_escapes_its_clip()
    {
        // 回归（A）：absolute 的包含块在裁剪容器之上时，ApplyClipChain 会跳过 static 祖先直到包含块，
        // 因此该容器不裁剪这个后代。层树必须一致（逃逸到外层上下文）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 60px; height: 60px; margin: 10px; overflow: clip;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: absolute; left: 90px; top: 10px; width: 60px; height: 60px; background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));

        using var bitmap = RenderFlattened(h);
        // 包含块在容器之上：整块 90..150 可见，不被 10..70 的容器裁剪。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(120, 40), 0.02f);
        ColorAssert.Near(Color.White, bitmap.GetPixel(40, 40), 0.02f);
    }

    [Fact]
    public void Absolute_descendant_with_containing_block_equal_to_clip_container_is_clipped()
    {
        // 回归（A）的对照：容器 position:relative 成为 absolute 后代的包含块时，ApplyClipChain 会收集
        // 容器自身的溢出裁剪，后代必须被裁剪（否则就是「逃逸」判定过宽）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "position: relative; width: 100px; height: 100px; margin: 10px; overflow: clip;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: absolute; left: 80px; top: 10px; width: 60px; height: 60px; background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));

        using var bitmap = RenderFlattened(h);
        // 裁剪范围内的部分是橙色；容器右边界（110）之外保持白色。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(100, 40), 0.02f);
        ColorAssert.Near(Color.White, bitmap.GetPixel(120, 40), 0.02f);
    }

    [Fact]
    public void Relative_descendant_of_non_scroll_clip_container_is_clipped()
    {
        // 回归（A）的对照：常规流 / relative 后代沿祖先链逐层裁剪，必须留在裁剪层内部。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 60px; height: 60px; margin: 10px; overflow: clip;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: relative; left: 50px; top: 10px; width: 60px; height: 40px; background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));

        using var bitmap = RenderFlattened(h);
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(65, 30), 0.02f);
        // 容器右边界（70）之外被裁剪。
        ColorAssert.Near(Color.White, bitmap.GetPixel(75, 30), 0.02f);
    }

    [Fact]
    public void Escaped_descendant_paints_after_in_container_sibling()
    {
        // 回归（A）：逃逸后代由外层上下文按层叠次序收集，画在容器内常规流兄弟之后（整帧的 zero 组在内容之后）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip;",
                    Children =
                    [
                        new Div { Id = "sib", Style = "width: 80px; height: 80px; margin: 10px; background-color: #00cc44;" },
                        new Div
                        {
                            Id = "pop",
                            Style = "position: fixed; left: 50px; top: 30px; width: 80px; height: 80px; background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 180);
        h.Frame();

        AssertParity(h);
        Assert.Equal(1, CountLayersWithId(h.Pipeline.LayerDescriptionTree!, h.El("pop").UniqueId));
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));
        Assert.Equal(1, CountFills(h, Color.Parse("#00cc44")));

        using var bitmap = RenderFlattened(h);
        // 重叠区域是逃逸后代（固定定位在兄弟之后绘制）。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(60, 50), 0.02f);
        // 容器之外同样是逃逸后代（没有被裁剪）。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(120, 50), 0.02f);
    }

    [Fact]
    public void Opaque_overflow_clip_background_covers_negative_z_descendant()
    {
        // 回归（B）：整帧里非层叠上下文容器的负 z 后代属于外层上下文，先于容器背景绘制，
        // 因此不透明背景会盖住它。层描述必须表达同样的次序（装饰在负 z 内容之后）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip; background-color: #eeeeee;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: relative; z-index: -1; left: 30px; top: 30px; width: 60px; height: 60px;"
                                  + " background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        // 后代只被收集一次（它被背景盖住，像素比较对「重复合成」不敏感）。
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));

        using var bitmap = RenderFlattened(h);
        ColorAssert.Near(Color.Parse("#eeeeee"), bitmap.GetPixel(70, 70), 0.02f);
        ColorAssert.Near(Color.Parse("#eeeeee"), bitmap.GetPixel(20, 20), 0.02f);
    }

    [Fact]
    public void Clip_container_outline_paints_before_positioned_descendant()
    {
        // 轮廓次序残余：整帧在容器内容之后、外层 zero / positive 后代之前画轮廓。
        // 负的 outline-offset 让轮廓压进内容盒，从而与被裁剪的 z-index 后代重叠。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 100px; height: 100px; margin: 10px; overflow: clip;"
                          + " outline: 3px solid #2266cc; outline-offset: -6px;",
                    Children =
                    [
                        new Div
                        {
                            Id = "pop",
                            Style = "position: relative; z-index: 1; left: 80px; top: 80px; width: 60px; height: 60px;"
                                  + " background-color: #ff8800;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 180);
        h.Frame();

        AssertParity(h);

        using var bitmap = RenderFlattened(h);
        // 后代在轮廓之后绘制：右内侧的轮廓带（x≈104..107）被橙色覆盖。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(105, 100), 0.02f);
    }


    [Fact]
    public void Overflow_clip_on_paragraph_box_clips_text_through_layer_tree()
    {
        // 回归（B）：overflow:clip 加在段落盒（Text）上时，层树也必须裁剪（此前只覆盖 BoxKind.Container）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "box",
                    Style = "width: 60px; margin: 10px; font-size: 16px;",
                    Children =
                    [
                        new Text("AAAAAAAAAA")
                        {
                            Id = "t",
                            Style = "overflow: clip; background-color: #ffeeee; white-space: nowrap;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; color: #000000; }", width: 220, height: 120);
        h.Frame();

        AssertParity(h);

        // 段落盒必须有一个带 Clip 的内容层。
        var textLayer = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Id.Value == h.El("t").UniqueId);
        Assert.NotNull(textLayer);
        Assert.NotNull(FindLayer(textLayer!, l => l.Clip is not null));

        using var bitmap = RenderFlattened(h);
        // 文本溢出到 60px 盒之外的第 7 个字符被裁剪掉，区域保持根背景。
        ColorAssert.Near(Color.White, bitmap.GetPixel(110, 16), 0.02f);
    }

    [Fact]
    public void Overflow_visible_on_paragraph_box_paints_overflowing_text_through_layer_tree()
    {
        // 回归（B）的对照组：同样的文本溢出，但不裁剪时字形必须画到盒外。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "box",
                    Style = "width: 60px; margin: 10px; font-size: 16px;",
                    Children =
                    [
                        new Text("AAAAAAAAAA")
                        {
                            Id = "t",
                            Style = "background-color: #ffeeee; white-space: nowrap;",
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; color: #000000; }", width: 220, height: 120);
        h.Frame();

        AssertParity(h);

        // 不裁剪的段落不需要提升层，整棵树里不应出现任何带 Clip 的层。
        Assert.Null(FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Clip is not null));

        using var bitmap = RenderFlattened(h);
        var outside = bitmap.GetPixel(110, 16);
        Assert.True(outside.R < 0.3f && outside.G < 0.3f && outside.B < 0.3f,
            $"不裁剪时溢出的字形应画到 60px 盒之外，实际 (110,16) = {outside}。");
    }

    [Fact]
    public void Clip_path_inline_subtree_applies_nested_non_scroll_clip_to_promoted_descendant()
    {
        // 回归（C）：clip-path 内联子树里的非滚动 overflow:clip 容器同样是收集边界，
        // 被提升的定位后代必须留在它内部并受它的裁剪（修复前被 clip-path 上下文收到外层，绕过裁剪）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "cp",
                    Style = "width: 130px; height: 100px; margin: 10px; clip-path: circle(50%);",
                    Children =
                    [
                        new Div
                        {
                            Id = "clip",
                            Style = "width: 90px; height: 80px; overflow: clip;",
                            Children =
                            [
                                new Div
                                {
                                    Style = "position: relative; z-index: 1; left: 70px; top: 50px; width: 60px; height: 60px;"
                                          + " background-color: #ff8800;",
                                },
                            ],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();

        AssertParity(h);

        using var bitmap = RenderFlattened(h);
        // (120,70) 在 clip-path 圆内，但在内层 overflow:clip 容器（右边界 100px）之外：必须被内层裁剪。
        ColorAssert.Near(Color.White, bitmap.GetPixel(120, 70), 0.02f);
        // 内层裁剪范围内的重叠区域是橙色。
        ColorAssert.Near(Color.Parse("#ff8800"), bitmap.GetPixel(90, 70), 0.02f);
    }

    /// <summary>
    /// 组合矩阵：容器类型（普通 / clip-path / 非滚动 overflow:clip / 滚动容器）× 层叠后代类型
    /// （z-index:1 / 负 z-index / 半透明 / absolute），每一格都必须与整帧路径逐字节一致（容差 0）。
    /// 容器背景保持透明，让这一组测试只约束「裁剪 / 边界 / 层叠项归属」，不掺入层叠次序与背景色的相互作用。
    /// </summary>
    [Theory]
    [MemberData(nameof(LayerBoundaryMatrix))]
    public void Layer_boundary_matrix_matches_full_frame(string container, string descendant)
    {
        string containerStyle = container switch
        {
            "clip-path" => "width: 120px; height: 100px; margin: 10px; clip-path: circle(50%);",
            "overflow-clip" => "width: 120px; height: 100px; margin: 10px; overflow: clip;",
            "scroll" => "width: 120px; height: 100px; margin: 10px; overflow: auto; scrollbar-width: none;",
            _ => "width: 120px; height: 100px; margin: 10px;",
        };
        string descendantStyle = descendant switch
        {
            "z-index:1" => "position: relative; z-index: 1; left: 30px; top: 30px; width: 60px; height: 60px;"
                         + " background-color: #ff8800;",
            "negative-z" => "position: relative; z-index: -1; left: 30px; top: 30px; width: 60px; height: 60px;"
                          + " background-color: #ff8800;",
            "translucent" => "width: 60px; height: 60px; margin-left: 30px; margin-top: 30px;"
                           + " background-color: #ff8800; opacity: 0.5;",
            "absolute" => "position: absolute; left: 30px; top: 30px; width: 60px; height: 60px;"
                        + " background-color: #ff8800;",
            _ => throw new ArgumentOutOfRangeException(nameof(descendant), descendant, null),
        };

        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "container",
                    Style = containerStyle,
                    Children = [new Div { Id = "item", Style = descendantStyle }],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();

        AssertParity(h);

        // 单次收集断言：每个格都必须只绘制一次后代的背景填充。只比较像素抓不到「同一块内容画两遍」——
        // 同一不透明颜色画两次像素完全相同。压平后的命令流里该颜色的填充命令必须恰好出现一次。
        Assert.Equal(1, CountFills(h, Color.Parse("#ff8800")));
    }

    public static IEnumerable<object[]> LayerBoundaryMatrix()
    {
        var containers = new[] { "plain", "clip-path", "overflow-clip", "scroll" };
        var descendants = new[] { "z-index:1", "negative-z", "translucent", "absolute" };
        foreach (var c in containers)
            foreach (var d in descendants)
                yield return new object[] { c, d };
    }

    [Fact]
    public void Overflow_clip_on_input_box_clips_through_layer_tree()
    {
        // 输入框同属 Paragraph 盒：overflow:clip 也必须产出带 Clip 的内容层。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Input
                {
                    Id = "i",
                    Value = "AAAAAAAAAA",
                    Style = "width: 60px; min-width: 0; overflow: clip; background-color: #ffeeee; font-size: 16px;",
                },
            ],
        }, ":root { background-color: #ffffff; color: #000000; }", width: 200, height: 120);
        h.Frame();

        AssertParity(h);

        var inputLayer = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Id.Value == h.El("i").UniqueId);
        Assert.NotNull(inputLayer);
        Assert.NotNull(FindLayer(inputLayer!, l => l.Clip is not null));

        using var bitmap = RenderFlattened(h);
        // 输入框节流到自身的边框盒（60px），溢出的字形不绘制。
        ColorAssert.Near(Color.White, bitmap.GetPixel(70, 12), 0.02f);
    }

    [Fact]
    public void Focused_input_caret_renders_identically_through_layer_tree()
    {
        // 段落的内联录制必须复用整帧路径的输入绘制（选区 / 插入点 / 输入法组合下划线）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children = [new Input { Id = "i", Value = "AB", Style = "width: 140px; height: 24px" }],
        }, ":root { background-color: #ffffff; color: #000000; }", width: 200, height: 120);
        h.Frame();
        h.El("i").Focus();
        h.Frame();

        AssertParity(h);
    }

    // ---------------------------------------------------------------- 结构

    [Fact]
    public void Root_is_a_content_layer_with_the_root_reason()
    {
        var h = Simple();
        var root = h.Pipeline.LayerDescriptionTree;
        Assert.NotNull(root);
        Assert.IsType<ContentLayerDescription>(root);
        Assert.True((root.Reasons & LayerReasons.Root) != 0);
    }

    [Fact]
    public void Opacity_element_becomes_an_effect_layer_with_the_opacity_reason()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children = [new Div { Id = "fade", Style = "width: 60px; height: 40px; background-color: #ff0000; opacity: 0.4" }],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        var effect = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l is EffectLayerDescription);
        Assert.NotNull(effect);
        Assert.True((effect!.Reasons & LayerReasons.Opacity) != 0);
        Assert.InRange(effect.Props.Opacity, 0.399f, 0.401f);
    }

    [Fact]
    public void Transformed_element_becomes_a_layer_without_a_will_change_reason()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children = [new Div { Id = "rot", Style = "width: 60px; height: 40px; background-color: #00ff00; transform: rotate(15deg)" }],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        var layer = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Id.Value == h.El("rot").UniqueId);
        Assert.NotNull(layer);
        Assert.False(layer!.Props.Transform.IsIdentity);
        // 普通 transform 不置 WillChange：只有真的声明了会建立层叠上下文的 will-change 才置。
        Assert.True((layer.Reasons & LayerReasons.WillChange) == 0, "普通 transform 不应带 WillChange 原因。");
    }

    [Fact]
    public void Will_change_transform_sets_the_will_change_reason()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children = [new Div { Id = "rot", Style = "width: 60px; height: 40px; background-color: #00ff00; transform: rotate(15deg); will-change: transform" }],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        var layer = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Id.Value == h.El("rot").UniqueId);
        Assert.NotNull(layer);
        Assert.True((layer!.Reasons & LayerReasons.WillChange) != 0, "声明 will-change: transform 时应带 WillChange 原因。");
    }

    [Fact]
    public void Rounded_overflow_container_sets_the_clip_with_radius_reason()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 120px; height: 80px; overflow: hidden; border-radius: 18px; background-color: #4488ff;",
                    Children = [new Div { Style = "width: 220px; height: 200px; background-color: #ff8800" }],
                },
            ],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        var scroll = FindLayer(h.Pipeline.LayerDescriptionTree!, l => l is ScrollLayerDescription && l.Id.Value < 0);
        Assert.NotNull(scroll);
        Assert.True((scroll!.Reasons & LayerReasons.ClipWithRadius) != 0, "圆角 overflow 容器的 ScrollLayer 应带 ClipWithRadius 原因。");
        Assert.False(scroll.Clip!.Value.IsRect);
    }

    [Fact]
    public void Layer_count_excludes_synthesized_content_segments()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Style = "width: 140px; height: 70px; background-color: #ff0000" },
                new Div { Style = "width: 90px; height: 40px; background-color: #00ff00; opacity: 0.5" },
            ],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        // 根层 + opacity 子层 = 2 个层；合成出来的内容段（负 ID）不计为层。
        Assert.Equal(2, h.Pipeline.LayerDescriptionCount);
        Assert.NotNull(FindLayer(h.Pipeline.LayerDescriptionTree!, l => l.Id.Value < 0 && l is ContentLayerDescription));
    }

    [Fact]
    public void Many_layer_children_get_unique_synthetic_ids()
    {
        // 滚动容器 + 交替的常规流内容与嵌套滚动层：每对产生一个内容段（段索引 > 1024）
        // 与一个 ScrollLayer；旧编码会让段索引侵入种类位并与 ScrollLayer 的 ID 冲突。
        const int pairs = 2100;
        var children = new NodeList();
        for (int i = 0; i < pairs; i++)
        {
            children.Add(new Div { Style = "height: 1px; background-color: #333333" });
            children.Add(new Div { Style = "height: 1px; overflow: hidden; background-color: #666666" });
        }
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "scroll",
                    Style = "width: 120px; height: 4400px; overflow: auto; scrollbar-width: none;",
                    Children = children,
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 4500);
        h.Frame();

        var ids = new HashSet<long>();
        int nodes = 0;
        CollectIds(h.Pipeline.LayerDescriptionTree!, ids, ref nodes);
        Assert.Equal(nodes, ids.Count);
        Assert.True(h.Pipeline.LayerDescriptionCount >= pairs, $"应至少包含 {pairs} 个子层，实际 {h.Pipeline.LayerDescriptionCount}。");
    }

    static void CollectIds(LayerDescription layer, HashSet<long> ids, ref int nodes)
    {
        nodes++;
        Assert.True(ids.Add(layer.Id.Value), $"层 ID 冲突：{layer.Id.Value}（{layer.GetType().Name}）");
        foreach (var child in layer.Children) CollectIds(child, ids, ref nodes);
    }

    [Fact]
    public void Nested_scroll_containers_produce_scroll_layers_with_correct_content_size()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "outer",
                    Style = "width: 160px; height: 110px; overflow: auto; scrollbar-width: none;",
                    Children =
                    [
                        new Div
                        {
                            Id = "inner",
                            Style = "width: 120px; height: 60px; overflow: auto; scrollbar-width: none;",
                            Children = [new Div { Style = "height: 120px; background-color: #ff3300" }],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }");
        h.Frame();

        var scrollLayers = new List<ScrollLayerDescription>();
        Collect(h.Pipeline.LayerDescriptionTree!, scrollLayers);
        Assert.True(scrollLayers.Count >= 2, $"嵌套滚动应至少有两个 ScrollLayer，实际 {scrollLayers.Count}。");

        var outer = h.Root.RootElement.ById("outer").ScrollController;
        var inner = h.Root.RootElement.ById("inner").ScrollController;
        Assert.Contains(scrollLayers, l => Nearly(l.ContentSize, outer.ContentSize));
        Assert.Contains(scrollLayers, l => Nearly(l.ContentSize, inner.ContentSize));
        foreach (var layer in scrollLayers)
            Assert.True((layer.Reasons & LayerReasons.Scroll) != 0, "滚动层必须带 Scroll 原因。");
    }

    // ---------------------------------------------------------------- 第二期：逃逸 / 裁剪 / 嵌套滚动 / SceneFrame 集成

    [Fact]
    public void Escaped_fixed_descendant_through_clip_and_stacking_context_matches_commands_and_pixels()
    {
        // ClipEscape：overflow:clip 容器内有 z-index 层叠上下文，其内部有 fixed 后代（逃逸所有祖先裁剪）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "clip",
                    Style = "width: 80px; height: 80px; margin: 10px; overflow: clip; background-color: #dddddd;",
                    Children =
                    [
                        new Div
                        {
                            Id = "mid",
                            Style = "position: relative; z-index: 1; width: 60px; height: 60px; background-color: #aaaaaa;",
                            Children =
                            [
                                new Div
                                {
                                    Id = "fix",
                                    Style = "position: fixed; left: 50px; top: 50px; width: 100px; height: 60px; background-color: #ff0000;",
                                },
                            ],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 150);
        h.Frame();

        AssertParity(h);
        using var bmp = RenderFlattened(h);
        // fixed 后代在 (130, 80) 处不被 80x80 的 #clip 裁掉。
        ColorAssert.Near(Color.Parse("#ff0000"), bmp.GetPixel(130, 80), 0.01f);
    }

    [Fact]
    public void Escaped_absolute_descendant_through_intermediate_stacking_context_matches_commands_and_pixels()
    {
        // containing block (#cb) 在 #clip 之上，#mid 是位于两者之间的无几何效果层叠上下文（ClipEscape = true）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "cb",
                    Style = "position: relative; width: 180px; height: 130px; margin: 10px;",
                    Children =
                    [
                        new Div
                        {
                            Id = "clip",
                            Style = "width: 70px; height: 70px; overflow: clip; background-color: #eeeeee;",
                            Children =
                            [
                                new Div
                                {
                                    Id = "mid",
                                    Style = "opacity: 0.9; width: 50px; height: 50px; background-color: #cccccc;",
                                    Children =
                                    [
                                        new Div
                                        {
                                            Id = "abs",
                                            Style = "position: absolute; left: 90px; top: 20px; width: 60px; height: 60px; background-color: #0044ff;",
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 220, height: 160);
        h.Frame();

        AssertParity(h);
        using var bmp = RenderFlattened(h);
        // #abs 不受 #clip（70x70）裁剪，经 0.9 不透明度的 #mid 合成在白色背景上呈 #1a57ff。
        ColorAssert.Near(Color.Parse("#1a57ff"), bmp.GetPixel(120, 50), 0.02f);
    }

    [Fact]
    public void Clip_path_containing_scroll_container_with_promoted_descendant_matches_commands_and_pixels()
    {
        // design/18 第一期已知缺口：clip-path 子树内的滚动容器含提升后代（z-index / transform）。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "cp",
                    Style = "width: 140px; height: 120px; margin: 10px; clip-path: circle(50%); background-color: #eeeeee;",
                    Children =
                    [
                        new Div
                        {
                            Id = "scroll",
                            Style = "width: 120px; height: 90px; overflow: auto; scrollbar-width: none; background-color: #dddddd;",
                            Children =
                            [
                                new Div { Style = "height: 40px; background-color: #ff8800" },
                                new Div
                                {
                                    Style = "position: relative; z-index: 2; width: 70px; height: 50px; background-color: #2266cc;"
                                          + " transform: rotate(15deg);",
                                },
                                new Div { Style = "height: 80px; background-color: #33aa55" },
                            ],
                        },
                    ],
                },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();
        h.El("scroll").ScrollController.JumpTo(0, 20);
        h.Frame();

        AssertParity(h);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Stretched_scroll_content_matches_the_flat_display_list(bool bottom, bool positioned)
    {
        var h = new PipelineHarness(new Div
        {
            Id = "scroll",
            Style = "width: 160px; height: 100px; overflow: auto; scrollbar-width: none; border: 3px solid #999999; border-radius: 12px;",
            Children =
            [
                new Div { Style = "height: 42px; background-color: #ee5500;" },
                new Div { Style = "height: 60px; background-color: #0088ff;" + (positioned ? "position: relative; z-index: 1;" : "") },
                new Div { Style = "height: 55px; background-color: #66aa33;" },
            ],
        }, ":root { background-color: #ffffff; }", width: 240, height: 180);
        h.Frame();
        var c = h.El("scroll").ScrollController;
        c._motionPhysics = ScrollPhysics.Stretch;
        c._dragging = true;
        c.SetMotion(0, bottom ? c.MaxOffsetY + 12 : -12);
        h.Frame();

        Assert.True(c.HasStretch);
        AssertParity(h);
    }

    [Fact]
    public void Root_viewport_stretch_with_nested_scroll_layer_and_fixed_child_matches_flat_display_list()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "inner",
                    Style = "width: 140px; height: 90px; overflow: auto; scrollbar-width: none; background-color: #eeeeee;",
                    Children =
                    [
                        new Div { Style = "height: 50px; background-color: #ee5500;" },
                        new Div { Style = "height: 80px; background-color: #0088ff;" },
                    ],
                },
                new Div
                {
                    Style = "position: relative; z-index: 1; height: 60px; background-color: #66aa33;",
                    Children =
                    [
                        new Div { Style = "position: fixed; left: 160px; top: 20px; width: 40px; height: 40px; background-color: #aa2288;" },
                    ],
                },
                new Div { Style = "height: 220px; background-color: #dddddd;" },
            ],
        }, ":root { background-color: #ffffff; }", width: 240, height: 180);
        h.Frame();
        var rootScroll = h.Root.RootElement.ScrollController;
        rootScroll._motionPhysics = ScrollPhysics.Stretch;
        rootScroll._dragging = true;
        rootScroll.SetMotion(0, -14);
        h.Frame();

        Assert.True(rootScroll.HasStretch);
        AssertParity(h);
    }

    [Fact]
    public void Scroll_container_with_negative_z_and_overlapping_sibling_matches_commands_and_pixels()
    {
        // design/18 第一期已知缺口：滚动容器本身不建层叠上下文，其负 z 后代画在容器背景之下、正 z 后代与外部后随兄弟按外层上下文排序。
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div
                {
                    Id = "scroll",
                    Style = "width: 120px; height: 90px; overflow: auto; scrollbar-width: none; background-color: #eeeeee80;",
                    Children =
                    [
                        new Div { Style = "position: relative; z-index: -1; width: 80px; height: 60px; background-color: #ff0000;" },
                        new Div { Style = "position: relative; z-index: 1; width: 80px; height: 60px; margin-top: -30px; background-color: #0000ff;" },
                        new Div { Style = "height: 100px; background-color: #cccccc;" },
                    ],
                },
                new Div { Style = "position: relative; z-index: 1; width: 90px; height: 50px; margin-top: -60px; margin-left: 30px; background-color: #00cc44;" },
            ],
        }, ":root { background-color: #ffffff; }", width: 200, height: 160);
        h.Frame();
        h.El("scroll").ScrollController.JumpTo(0, 15);
        h.Frame();

        AssertParity(h);
    }

    [Fact]
    public void SceneFrame_and_SceneDiff_track_changes_across_frames_without_breaking_damage()
    {
        var h = new PipelineHarness(new Div
        {
            Id = "root",
            Children =
            [
                new Div { Id = "box", Style = "width: 80px; height: 40px; background-color: #ff0000" },
                new Div { Id = "fade", Style = "width: 60px; height: 40px; background-color: #00ff00; opacity: 0.5" },
            ],
        }, ":root { background-color: #ffffff; } .alt { background-color: #0000ff !important; }", width: 200, height: 140);

        h.Frame();
        var frame1 = h.Pipeline.SceneFrame;
        Assert.NotNull(frame1);
        Assert.Null(h.Pipeline.LastSceneDiff);
        AssertParity(h);

        h.El("box").SetInlineStyle("width: 80px; height: 40px; background-color: #0000ff");
        h.Frame();
        var frame2 = h.Pipeline.SceneFrame;
        var diff = h.Pipeline.LastSceneDiff;
        Assert.NotNull(frame2);
        Assert.NotNull(diff);
        Assert.False(diff!.IsEmpty);
        Assert.NotNull(h.Pipeline.LastDamage);
        AssertParity(h);
    }

    // ---------------------------------------------------------------- 工具

    static PipelineHarness Simple() => new(new Div
    {
        Id = "root",
        Children = [new Div { Style = "width: 50px; height: 40px; background-color: #ff0000" }],
    }, ":root { background-color: #ffffff; }");

    static bool Nearly(Size a, Size b) => Math.Abs(a.Width - b.Width) < 0.5f && Math.Abs(a.Height - b.Height) < 0.5f;

    static LayerDescription? FindLayer(LayerDescription layer, Func<LayerDescription, bool> predicate)
    {
        if (predicate(layer)) return layer;
        foreach (var child in layer.Children)
        {
            var found = FindLayer(child, predicate);
            if (found is not null) return found;
        }
        return null;
    }

    static void Collect(LayerDescription layer, List<ScrollLayerDescription> output)
    {
        if (layer is ScrollLayerDescription scroll) output.Add(scroll);
        foreach (var child in layer.Children) Collect(child, output);
    }

    static int CountLayersWithId(LayerDescription layer, long id)
    {
        int count = layer.Id.Value == id ? 1 : 0;
        foreach (var child in layer.Children) count += CountLayersWithId(child, id);
        return count;
    }

    /// <summary>层树 → 构建器 → 压平（用于内容命令断言）。</summary>
    static DisplayList Flattened(PipelineHarness h)
    {
        var description = h.Pipeline.LayerDescriptionTree;
        Assert.NotNull(description);
        var tree = new LayerTreeBuilder().Build(description!);
        return SceneFlattener.Flatten(tree.Root);
    }

    /// <summary>层树 → 构建器 → 压平 → 软件后端渲染（用于独立的像素断言）。</summary>
    static Bitmap RenderFlattened(PipelineHarness h) => RenderDisplayList(h, Flattened(h));

    /// <summary>
    /// 压平后的命令流里用指定纯色填充背景（FillRect / FillRoundRect，按矩形或圆角矩形）的次数。
    /// 用来断言「同一元素只收集一次」：同色内容画两遍时像素不变，但填充命令会翻倍。
    /// </summary>
    static int CountFills(PipelineHarness h, Color color)
    {
        int count = 0;
        FrameWalker.Walk(Flattened(h), (DrawOp op, Point _, ref DisplayListReader reader) =>
        {
            switch (op)
            {
                case DrawOp.FillRect:
                    if (SameColor(reader.Read<FillRectCmd>().Paint, color)) count++;
                    break;
                case DrawOp.FillRoundRect:
                    if (SameColor(reader.Read<FillRoundRectCmd>().Paint, color)) count++;
                    break;
            }
        });
        return count;
    }

    static bool SameColor(in PaintData paint, Color color)
    {
        if (!paint.IsSolid) return false;
        var c = paint.Color;
        return Math.Abs(c.R - color.R) < 0.004f && Math.Abs(c.G - color.G) < 0.004f
               && Math.Abs(c.B - color.B) < 0.004f && Math.Abs(c.A - color.A) < 0.004f;
    }

    /// <summary>把层树经构建器 → 压平 → 软件后端渲染，与整帧 DisplayList 进行逐命令与逐字节对照。</summary>
    static void AssertParity(PipelineHarness h)
    {
        var flattened = Flattened(h);
        var tree = new LayerTreeBuilder().Build(h.Pipeline.LayerDescriptionTree!);

        AssertCommandParity(h.Pipeline.Frame, flattened);

        using var reference = RenderDisplayList(h, h.Pipeline.Frame);
        using var actual = RenderDisplayList(h, flattened);

        var expected = reference.ToRgbaUnpremultiplied();
        var got = actual.ToRgbaUnpremultiplied();
        Assert.Equal(expected.Length, got.Length);

        int differing = 0, max = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            int d = Math.Abs(expected[i] - got[i]);
            if (d == 0) continue;
            differing++;
            if (d > max) max = d;
        }

        Assert.True(differing == 0,
            $"层树压平的渲染必须与整帧 DisplayList 逐字节一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {max}；层数 {tree.LayerCount}。");
    }

    static void AssertCommandParity(DisplayList expected, DisplayList actual)
    {
        var expCmds = ExtractNormalizedCommands(expected);
        var actCmds = ExtractNormalizedCommands(actual);
        Assert.True(expCmds.Count == actCmds.Count,
            $"Command count mismatch: expected {expCmds.Count}, actual {actCmds.Count}.\nExpected:\n  {string.Join("\n  ", expCmds)}\nActual:\n  {string.Join("\n  ", actCmds)}");
        for (int i = 0; i < expCmds.Count; i++)
        {
            Assert.Equal(expCmds[i], actCmds[i]);
        }
    }

    static List<string> ExtractNormalizedCommands(DisplayList list)
    {
        var result = new List<string>();
        ExtractNormalizedCommands(list, System.Numerics.Matrix3x2.Identity, result, 0);
        return result;
    }

    static void ExtractNormalizedCommands(DisplayList list, System.Numerics.Matrix3x2 rootCtm, List<string> output, int depth)
    {
        if (depth > 256) throw new InvalidOperationException("DisplayList nesting too deep");
        var stack = new Stack<System.Numerics.Matrix3x2>();
        var ctm = rootCtm;
        var r = list.GetReader();
        while (r.MoveNext())
        {
            switch (r.Op)
            {
                case DrawOp.Save:
                    stack.Push(ctm);
                    break;
                case DrawOp.Restore:
                    if (stack.Count > 0) ctm = stack.Pop();
                    break;
                case DrawOp.Translate:
                {
                    var t = r.Read<TranslateCmd>();
                    ctm = ctm.PreTranslate(t.Dx, t.Dy);
                    break;
                }
                case DrawOp.Transform:
                {
                    var t = r.Read<TransformCmd>();
                    ctm = t.Matrix * ctm;
                    break;
                }
                case DrawOp.DrawDisplayList:
                {
                    var child = r.GetResource<DisplayList>(r.Read<DrawDisplayListCmd>().DisplayListRef);
                    ExtractNormalizedCommands(child, ctm, output, depth + 1);
                    break;
                }
                default:
                    output.Add(FormatCommand(r.Op, ctm, ref r));
                    break;
            }
        }
    }

    static string FormatCommand(DrawOp op, in System.Numerics.Matrix3x2 ctm, ref DisplayListReader r)
    {
        bool pureTranslation = ctm.M11 == 1f && ctm.M12 == 0f && ctm.M21 == 0f && ctm.M22 == 1f;
        float tx = pureTranslation ? ctm.M31 : 0f;
        float ty = pureTranslation ? ctm.M32 : 0f;
        string ctmStr = pureTranslation
            ? "I"
            : FormattableString.Invariant($"[{ctm.M11:G6},{ctm.M12:G6},{ctm.M21:G6},{ctm.M22:G6},{ctm.M31:G6},{ctm.M32:G6}]");

        switch (op)
        {
            case DrawOp.FillRect:
            {
                var c = r.Read<FillRectCmd>();
                return FormattableString.Invariant($"FillRect {ctmStr} {FmtRect(c.Rect, tx, ty)} {FmtPaint(c.Paint)}");
            }
            case DrawOp.FillRoundRect:
            {
                var c = r.Read<FillRoundRectCmd>();
                return FormattableString.Invariant($"FillRoundRect {ctmStr} {FmtRoundRect(c.Shape, tx, ty)} {FmtPaint(c.Paint)}");
            }
            case DrawOp.StrokeRect:
            {
                var c = r.Read<StrokeRectCmd>();
                return FormattableString.Invariant($"StrokeRect {ctmStr} {FmtRect(c.Rect, tx, ty)} {FmtPaint(c.Paint)} {c.StrokeRef}");
            }
            case DrawOp.StrokeRoundRect:
            {
                var c = r.Read<StrokeRoundRectCmd>();
                return FormattableString.Invariant($"StrokeRoundRect {ctmStr} {FmtRoundRect(c.Shape, tx, ty)} {FmtPaint(c.Paint)} {c.StrokeRef}");
            }
            case DrawOp.ClipRect:
            {
                var c = r.Read<ClipRectCmd>();
                return FormattableString.Invariant($"ClipRect {ctmStr} {FmtRect(c.Rect, tx, ty)}");
            }
            case DrawOp.ClipRoundRect:
            {
                var c = r.Read<ClipRoundRectCmd>();
                return FormattableString.Invariant($"ClipRoundRect {ctmStr} {FmtRoundRect(c.Shape, tx, ty)}");
            }
            case DrawOp.ClipPath:
            {
                var c = r.Read<ClipPathCmd>();
                var path = r.GetResource<VectorPath>(c.PathRef);
                return FormattableString.Invariant($"ClipPath {ctmStr} {FmtRect(path.Bounds, tx, ty)} {path.Verbs.Length}");
            }
            case DrawOp.DrawBoxShadow:
            {
                var c = r.Read<BoxShadowCmd>();
                return FormattableString.Invariant($"DrawBoxShadow {ctmStr} {FmtRoundRect(c.Shape, tx, ty)} ({c.OffsetX:G6},{c.OffsetY:G6},{c.Blur:G6},{c.Spread:G6},{c.Inset}) {c.Color}");
            }
            case DrawOp.DrawGlyphRun:
            {
                var c = r.Read<DrawGlyphRunCmd>();
                return FormattableString.Invariant($"DrawGlyphRun {ctmStr} ({c.Origin.X + tx:G6},{c.Origin.Y + ty:G6}) {FmtPaint(c.Paint)} {r.GetGlyphRun(c).Bounds}");
            }
            case DrawOp.DrawImage:
            {
                var c = r.Read<DrawImageCmd>();
                return FormattableString.Invariant($"DrawImage {ctmStr} {c.Src} -> {FmtRect(c.Dst, tx, ty)} {c.Opacity:G6}");
            }
            case DrawOp.PushLayer:
            {
                var c = r.Read<PushLayerCmd>();
                return FormattableString.Invariant($"PushLayer {ctmStr} {c.Opacity:G6} {c.BlendMode} {c.HasFilter}");
            }
            case DrawOp.PopLayer:
                return "PopLayer";
            case DrawOp.DrawBackdrop:
            {
                var c = r.Read<DrawBackdropCmd>();
                return FormattableString.Invariant($"DrawBackdrop {ctmStr} {FmtRoundRect(c.Shape, tx, ty)} {c.Opacity:G6}");
            }
            default:
                return FormattableString.Invariant($"{op} {ctmStr}");
        }

        static string FmtRect(Rect r, float dx, float dy) =>
            FormattableString.Invariant($"({r.X + dx:G6},{r.Y + dy:G6},{r.Width:G6},{r.Height:G6})");

        static string FmtRoundRect(in RoundRect rr, float dx, float dy) =>
            FormattableString.Invariant($"({rr.Rect.X + dx:G6},{rr.Rect.Y + dy:G6},{rr.Rect.Width:G6},{rr.Rect.Height:G6}; {rr.TopLeft.Width:G4},{rr.TopRight.Width:G4},{rr.BottomRight.Width:G4},{rr.BottomLeft.Width:G4})");

        static string FmtPaint(in PaintData p) =>
            p.IsSolid ? p.Color.ToString() : FormattableString.Invariant($"brush:{p.BrushRef}:{p.BlendMode}");
    }

    static Bitmap RenderDisplayList(PipelineHarness h, DisplayList list)
    {
        var backend = new SoftwareRenderBackend();
        var px = PixelSize.FromSize(h.Pipeline.Viewport, h.Pipeline.Scale);
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(px, h.Pipeline.Scale);
        target.Render(list, new RenderOptions(Color.White));
        var copy = new Bitmap(px);
        target.Bitmap.CopyTo(copy);
        return copy;
    }
}
