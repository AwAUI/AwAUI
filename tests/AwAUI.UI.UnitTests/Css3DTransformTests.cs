using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// CSS 3D 透视变换、<c>transform-style: preserve-3d</c> 深度排序与扁平化规则、
/// <c>backface-visibility: hidden</c> 透视正背面判定以及 3D 命中测试单元测试。
/// </summary>
public class Css3DTransformTests
{
    const float Deg = MathF.PI / 180f;

    static List<PushPerspectiveLayerCmd> CollectPerspectiveLayers(DisplayList list)
    {
        var result = new List<PushPerspectiveLayerCmd>();
        FrameWalker.Walk(list, (DrawOp op, Point _, ref DisplayListReader reader) =>
        {
            if (op == DrawOp.PushPerspectiveLayer)
                result.Add(reader.Read<PushPerspectiveLayerCmd>());
        });
        return result;
    }

    static List<Color> CollectSolidFillColors(DisplayList list)
    {
        var colors = new List<Color>();
        FrameWalker.Walk(list, (DrawOp op, Point _, ref DisplayListReader reader) =>
        {
            if (op == DrawOp.FillRect)
            {
                var c = reader.Read<FillRectCmd>();
                if (c.Paint.IsSolid) colors.Add(c.Paint.Color);
            }
            else if (op == DrawOp.FillRoundRect)
            {
                var c = reader.Read<FillRoundRectCmd>();
                if (c.Paint.IsSolid) colors.Add(c.Paint.Color);
            }
        });
        return colors;
    }

    static Point ProjectPoint(float x, float y, in Matrix4x4 m)
    {
        float px = x * m.M11 + y * m.M21 + m.M41;
        float py = x * m.M12 + y * m.M22 + m.M42;
        float pw = x * m.M14 + y * m.M24 + m.M44;
        return new Point(px / pw, py / pw);
    }

    // ------------------------------------------------------------ 1. 2D 快路径零回归

    [Theory]
    [InlineData("transform: rotate(45deg);")]
    [InlineData("transform: translate(20px, 10px) scale(1.5);")]
    [InlineData("transform: skewX(15deg);")]
    [InlineData("translate: 30px 10px; rotate: 20deg; scale: 1.2;")]
    public void Pure_2d_transforms_use_DrawOp_Transform_and_never_emit_PushPerspectiveLayer(string transformCss)
    {
        var h = new PipelineHarness(
            new Div { Id = "box", Class = "box" },
            $"root {{ background-color: #ffffff; }} .box {{ position: absolute; left: 100px; top: 80px; width: 100px; height: 60px; background-color: #ff0000; {transformCss} }}",
            400, 300);

        var ops = FrameWalker.Ops(h.Pipeline.Frame);
        Assert.Contains(DrawOp.Transform, ops);
        Assert.DoesNotContain(DrawOp.PushPerspectiveLayer, ops);
    }

    // ------------------------------------------------------------ 2. perspective + 3D 旋转 / 平移

    [Fact]
    public void Parent_perspective_with_rotateY_emits_PushPerspectiveLayer_with_expected_M14_and_M34()
    {
        var h = new PipelineHarness(
            new Div { Id = "stage", Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; perspective-origin: 50% 50%; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #ff0000; transform: rotateY(45deg); }
            """,
            400, 300);

        var ops = FrameWalker.Ops(h.Pipeline.Frame);
        Assert.Contains(DrawOp.PushPerspectiveLayer, ops);
        Assert.DoesNotContain(DrawOp.Transform, ops);

        var layers = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(layers);
        var m = layers[0].Transform;
        Assert.Equal(MathF.Sin(45f * Deg) / 800f, m.M14, 5);
        Assert.Equal(0f, m.M24, 5);
        Assert.Equal(-MathF.Cos(45f * Deg) / 800f, m.M34, 5);
        Assert.Equal(1f, layers[0].Opacity, 4);
        Assert.Equal(0, layers[0].BackfaceHidden);
    }

    [Fact]
    public void Parent_perspective_with_rotateX_emits_PushPerspectiveLayer_with_expected_M24_and_M34()
    {
        var h = new PipelineHarness(
            new Div { Id = "stage", Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 600px; perspective-origin: 25% 75%; }
            .card { position: absolute; left: 100px; top: 100px; width: 120px; height: 80px; background-color: #00aa00; transform: rotateX(30deg); }
            """,
            400, 300);

        var layers = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(layers);
        var m = layers[0].Transform;
        Assert.Equal(0f, m.M14, 5);
        Assert.Equal(-MathF.Sin(30f * Deg) / 600f, m.M24, 5);
        Assert.Equal(-MathF.Cos(30f * Deg) / 600f, m.M34, 5);
    }

    [Fact]
    public void Self_perspective_function_and_parent_perspective_translateZ_emit_PushPerspectiveLayer()
    {
        var h1 = new PipelineHarness(
            new Div { Id = "card", Class = "card" },
            """
            root { background-color: #ffffff; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #ff0000; transform: perspective(500px) rotateY(45deg); }
            """,
            400, 300);

        var l1 = CollectPerspectiveLayers(h1.Pipeline.Frame);
        Assert.Single(l1);
        Assert.Equal(MathF.Sin(45f * Deg) / 500f, l1[0].Transform.M14, 5);
        Assert.Equal(-MathF.Cos(45f * Deg) / 500f, l1[0].Transform.M34, 5);

        var h2 = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #0000ff; transform: translateZ(200px); }
            """,
            400, 300);

        var l2 = CollectPerspectiveLayers(h2.Pipeline.Frame);
        Assert.Single(l2);
        Assert.Equal(-1f / 800f, l2[0].Transform.M34, 5);
        Assert.Equal(0.75f, l2[0].Transform.M44, 5);
    }

    // ------------------------------------------------------------ 3. backface-visibility: hidden

    [Fact]
    public void Backface_visibility_hidden_skips_paint_and_hit_for_rotateY_180()
    {
        var h = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #ff0000;
                    transform: rotateY(180deg) translateZ(20px); backface-visibility: hidden; }
            """,
            400, 300);

        Assert.Empty(CollectPerspectiveLayers(h.Pipeline.Frame));
        Assert.DoesNotContain(Color.Parse("#ff0000"), CollectSolidFillColors(h.Pipeline.Frame));
        Assert.NotSame(h.El("card"), h.Pipeline.HitTest(new Point(150, 150)));
    }

    [Fact]
    public void Backface_visibility_uses_perspective_projected_signed_area_under_strong_offcenter_perspective()
    {
        // perspective-origin 在左侧 (0, 150)、d = 200，卡片中心在 x = 300：
        // 1) rotateY(70deg) 时 M33 = cos(70°) > 0，但从 (0, 150, +200) 看过去正法线 (+sin70°, 0, +cos70°) 背离视线 (-300, 0, +200)，应判定为背面隐藏！
        var hiddenHarness = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 200px; perspective-origin: 0px 150px; }
            .card { position: absolute; left: 260px; top: 100px; width: 80px; height: 100px; background-color: #ff0000;
                    transform: rotateY(70deg); backface-visibility: hidden; }
            """,
            400, 300);

        Assert.Empty(CollectPerspectiveLayers(hiddenHarness.Pipeline.Frame));
        Assert.DoesNotContain(Color.Parse("#ff0000"), CollectSolidFillColors(hiddenHarness.Pipeline.Frame));
        Assert.NotSame(hiddenHarness.El("card"), hiddenHarness.Pipeline.HitTest(new Point(300, 150)));

        // 2) rotateY(-110deg) 时 M33 = cos(-110°) < 0，但卡片正面朝向左侧相机 (0, 150, +200)，应判定为正面可见且可命中！
        var visibleHarness = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 200px; perspective-origin: 0px 150px; }
            .card { position: absolute; left: 260px; top: 100px; width: 80px; height: 100px; background-color: #00aa00;
                    transform: rotateY(-110deg); backface-visibility: hidden; }
            """,
            400, 300);

        var layers = CollectPerspectiveLayers(visibleHarness.Pipeline.Frame);
        Assert.Single(layers);
        Assert.Contains(Color.Parse("#00aa00"), CollectSolidFillColors(visibleHarness.Pipeline.Frame));
        var projectedCenter = ProjectPoint(300, 150, layers[0].Transform);
        Assert.Same(visibleHarness.El("card"), visibleHarness.Pipeline.HitTest(projectedCenter));
    }

    // ------------------------------------------------------------ 4. transform-style: preserve-3d 深度排序与扁平化

    [Fact]
    public void Preserve_3d_paints_far_plane_before_near_plane_regardless_of_dom_order()
    {
        // DOM 顺序：near (red, +60px) 在前，far (blue, -60px) 在后；
        // 在 preserve-3d 下必须由远到近录制：先蓝后红，且命中中心应命中 near (red)。
        var h = new PipelineHarness(
            new Div
            {
                Id = "scene", Class = "scene",
                Children =
                [
                    new Div { Id = "near", Class = "plane near" },
                    new Div { Id = "far", Class = "plane far" },
                ],
            },
            """
            root { background-color: #ffffff; }
            .scene { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; transform-style: preserve-3d; }
            .plane { position: absolute; left: 100px; top: 100px; width: 120px; height: 100px; }
            .near { background-color: #ff0000; transform: translateZ(60px); }
            .far { background-color: #0000ff; transform: translateZ(-60px); }
            """,
            400, 300);

        var layers = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Equal(2, layers.Count);

        var fills = CollectSolidFillColors(h.Pipeline.Frame);
        int blueIdx = fills.IndexOf(Color.Parse("#0000ff"));
        int redIdx = fills.IndexOf(Color.Parse("#ff0000"));
        Assert.True(blueIdx >= 0 && redIdx >= 0, "Expected both planes to be painted.");
        Assert.True(blueIdx < redIdx, $"Expected far (blue, idx={blueIdx}) to be painted before near (red, idx={redIdx}).");

        Assert.Same(h.El("near"), h.Pipeline.HitTest(new Point(160, 150)));
    }

    [Fact]
    public void Preserve_3d_flip_card_switches_visible_face_and_clickable_button_at_180deg()
    {
        int frontClicks = 0, backClicks = 0;
        var h = new PipelineHarness(
            new Div
            {
                Class = "stage",
                Children =
                [
                    new Div
                    {
                        Id = "card", Class = "card",
                        Children =
                        [
                            new Div
                            {
                                Id = "front", Class = "face front",
                                Children = [new Div { Id = "front-btn", Class = "btn", OnClick = _ => frontClicks++ }],
                            },
                            new Div
                            {
                                Id = "back", Class = "face back",
                                Children = [new Div { Id = "back-btn", Class = "btn", OnClick = _ => backClicks++ }],
                            },
                        ],
                    },
                ],
            },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; }
            .card { position: absolute; left: 100px; top: 80px; width: 200px; height: 140px; transform-style: preserve-3d; transform: rotateY(0deg); }
            .face { position: absolute; left: 0; top: 0; width: 200px; height: 140px; backface-visibility: hidden; }
            .front { background-color: #ff0000; }
            .back { background-color: #0000ff; transform: rotateY(180deg); }
            .btn { position: absolute; left: 50px; top: 40px; width: 100px; height: 60px; background-color: #00ff00; }
            """,
            400, 300);

        // 0deg：仅正面绘制，点击命中正面按钮
        var fills0 = CollectSolidFillColors(h.Pipeline.Frame);
        Assert.Contains(Color.Parse("#ff0000"), fills0);
        Assert.DoesNotContain(Color.Parse("#0000ff"), fills0);
        Assert.Same(h.El("front-btn"), h.Pipeline.HitTest(new Point(200, 150)));
        h.Click(200, 150);
        Assert.Equal(1, frontClicks);
        Assert.Equal(0, backClicks);

        // 翻转到 180deg：仅背面绘制，点击命中背面按钮
        h.El("card").SetStyleOverride("transform", "rotateY(180deg)");
        h.Frame();

        var fills180 = CollectSolidFillColors(h.Pipeline.Frame);
        Assert.DoesNotContain(Color.Parse("#ff0000"), fills180);
        Assert.Contains(Color.Parse("#0000ff"), fills180);
        Assert.Same(h.El("back-btn"), h.Pipeline.HitTest(new Point(200, 150)));
        h.Click(200, 150);
        Assert.Equal(1, frontClicks);
        Assert.Equal(1, backClicks);
    }

    [Theory]
    [InlineData("opacity: 0.9;")]
    [InlineData("overflow: hidden;")]
    [InlineData("filter: blur(1px);")]
    [InlineData("clip-path: inset(0);")]
    [InlineData("mix-blend-mode: multiply;")]
    [InlineData("isolation: isolate;")]
    [InlineData("contain: paint;")]
    public void Flattening_properties_force_preserve_3d_to_flat_and_restore_dom_paint_order(string flatteningCss)
    {
        // DOM 顺序：near (red, +60px) 在前，far (blue, -60px) 在后；
        // 扁平化属性打断 preserve-3d 后，按普通 DOM / 层叠顺序绘制：先红后蓝。
        var h = new PipelineHarness(
            new Div
            {
                Id = "scene", Class = "scene",
                Children =
                [
                    new Div { Id = "near", Class = "plane near" },
                    new Div { Id = "far", Class = "plane far" },
                ],
            },
            $$"""
            root { background-color: #ffffff; }
            .scene { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; transform-style: preserve-3d; {{flatteningCss}} }
            .plane { position: absolute; left: 100px; top: 100px; width: 120px; height: 100px; }
            .near { background-color: #ff0000; transform: translateZ(60px); }
            .far { background-color: #0000ff; transform: translateZ(-60px); }
            """,
            400, 300);

        var fills = CollectSolidFillColors(h.Pipeline.Frame);
        int redIdx = fills.IndexOf(Color.Parse("#ff0000"));
        int blueIdx = fills.IndexOf(Color.Parse("#0000ff"));
        Assert.True(redIdx >= 0 && blueIdx >= 0, "Expected both planes to be painted.");
        Assert.True(redIdx < blueIdx, $"Expected flattened DOM order (red idx={redIdx} before blue idx={blueIdx}) for '{flatteningCss}'.");
    }

    [Fact]
    public void Preserve_3d_intersecting_planes_arbitrate_hit_test_by_closest_camera_depth()
    {
        // .flat 位于 z = 0；.tilted 绕中心 (200, 150) 做 rotateY(45deg)：
        // 左侧 x < 200 伸出屏幕（z > 0），右侧 x > 200 陷入屏幕（z < 0）。
        // 即使 .tilted 在 DOM 中排在 .flat 后面，左侧应命中 .tilted，右侧应命中 .flat！
        var h = new PipelineHarness(
            new Div
            {
                Class = "scene",
                Children =
                [
                    new Div { Id = "flat", Class = "plane flat" },
                    new Div { Id = "tilted", Class = "plane tilted" },
                ],
            },
            """
            root { background-color: #ffffff; }
            .scene { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; transform-style: preserve-3d; }
            .plane { position: absolute; left: 100px; top: 100px; width: 200px; height: 100px; }
            .flat { background-color: #0000ff; }
            .tilted { background-color: #ff0000; transform: rotateY(45deg); }
            """,
            400, 300);

        Assert.Same(h.El("tilted"), h.Pipeline.HitTest(new Point(150, 150)));
        Assert.Same(h.El("flat"), h.Pipeline.HitTest(new Point(240, 150)));
    }

    // ------------------------------------------------------------ 5. 3D 透视命中测试（含子按钮与梯形投影边界）

    [Fact]
    public void Perspective_3d_transformed_card_and_button_hit_projected_trapezoid_and_miss_untransformed_exterior()
    {
        int clicks = 0;
        var h = new PipelineHarness(
            new Div
            {
                Class = "stage",
                Children =
                [
                    new Div
                    {
                        Id = "card", Class = "card",
                        Children = [new Div { Id = "btn", Class = "btn", OnClick = _ => clicks++ }],
                    },
                ],
            },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 400px; perspective-origin: 200px 150px; }
            .card { position: absolute; left: 100px; top: 100px; width: 200px; height: 100px; background-color: #ff0000; transform: rotateY(45deg); }
            .btn { position: absolute; left: 10px; top: 10px; width: 60px; height: 80px; background-color: #00aa00; }
            """,
            400, 300);

        var layers = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(layers);
        var m = layers[0].Transform;

        // 左侧近端（x=100）因透视放大，y=100 投影到约 y=89.26（超出原 [100, 200] 盒的顶边！）
        var nearTopCorner = ProjectPoint(100, 100, in m);
        Assert.True(nearTopCorner.Y < 95f, $"Expected perspective-enlarged near top corner Y < 95, got {nearTopCorner}");

        // (130, 95) 在原未变换盒子 [100..300, 100..200] 之外，但在透视放大后的梯形内部 -> 必须命中 .card！
        Assert.Same(h.El("card"), h.Pipeline.HitTest(new Point(130, 95)));

        // 右侧远端（x=300）因透视缩小，投影 x ≈ 260.1、顶边 y ≈ 107.5
        var farRightTop = ProjectPoint(300, 100, in m);
        Assert.True(farRightTop.X < 270f && farRightTop.Y > 105f, $"Unexpected far right corner {farRightTop}");

        // (290, 150) 在原未变换盒子内部，但在透视缩小的右侧外部 -> 不得命中！
        Assert.NotSame(h.El("card"), h.Pipeline.HitTest(new Point(290, 150)));
        // (250, 102) 在原未变换盒子内部，但在透视缩小的远端顶边之外 -> 不得命中！
        Assert.NotSame(h.El("card"), h.Pipeline.HitTest(new Point(250, 102)));

        // 子按钮（局部 [110..170, 110..190]）中心 (140, 150) 经透视投影后精确命中并触发点击
        var btnProjected = ProjectPoint(140, 150, in m);
        Assert.Same(h.El("btn"), h.Pipeline.HitTest(btnProjected));
        h.Click(btnProjected.X, btnProjected.Y);
        Assert.Equal(1, clicks);

        // TryMapToElement 反向映射到局部中心 (140, 150)
        Assert.True(h.Pipeline.TryMapToElement(h.El("btn"), btnProjected, out var unprojected));
        Assert.Equal(140f, unprojected.X, 1);
        Assert.Equal(150f, unprojected.Y, 1);
    }

    // ------------------------------------------------------------ 6. 近平面防护、包围盒与增量更新

    [Fact]
    public void Near_plane_crossing_and_behind_camera_elements_stay_finite_and_safe()
    {
        // 完全在相机平面或相机背后（w <= 0）的元素跳过绘制且不可命中
        var behind = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 200px; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #ff0000; transform: translateZ(250px); }
            """,
            400, 300);

        Assert.Empty(CollectPerspectiveLayers(behind.Pipeline.Frame));
        Assert.NotSame(behind.El("card"), behind.Pipeline.HitTest(new Point(150, 150)));
        Assert.True(behind.Pipeline.Frame.Bounds.IsFinite);

        // 跨越近平面的倾斜元素：包围盒与损伤矩形必须有限且不爆炸为 NaN/Infinity
        var straddling = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 100px; }
            .card { position: absolute; left: 50px; top: 100px; width: 300px; height: 100px; background-color: #ff0000; transform: rotateY(70deg); }
            """,
            400, 300);

        var tb = straddling.Pipeline.GetTransformedBounds(straddling.El("card"));
        Assert.True(tb.IsFinite, $"Transformed bounds should be finite, got {tb}");
        Assert.True(straddling.Pipeline.Frame.Bounds.IsFinite);
    }

    [Fact]
    public void Incremental_3d_transform_change_skips_relayout_and_reports_projected_damage()
    {
        var h = new PipelineHarness(
            new Div { Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 600px; }
            .card { position: absolute; left: 100px; top: 100px; width: 120px; height: 80px; background-color: #ff0000; transform: rotateY(20deg); }
            """,
            400, 300);

        h.El("card").SetStyleOverride("transform", "rotateY(55deg)");
        h.Frame();

        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        Assert.NotNull(h.Pipeline.LastDamage);
        var d = h.Pipeline.LastDamage!.Value;
        Assert.True(d.IsFinite && d.Width > 0 && d.Height > 0, $"Expected finite non-empty damage, got {d}");
        var layers = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(layers);
        Assert.Equal(MathF.Sin(55f * Deg) / 600f, layers[0].Transform.M14, 5);
    }

    [Fact]
    public void Preserve_3d_cube_depth_sorts_six_faces_and_culls_three_backfaces_when_hidden()
    {
        static PipelineHarness BuildCube(string extraFaceCss) => new(
            new Div
            {
                Class = "stage",
                Children =
                [
                    new Div
                    {
                        Id = "cube", Class = "cube",
                        Children =
                        [
                            new Div { Id = "front", Class = "face front" },
                            new Div { Id = "back", Class = "face back" },
                            new Div { Id = "right", Class = "face right" },
                            new Div { Id = "left", Class = "face left" },
                            new Div { Id = "top", Class = "face top" },
                            new Div { Id = "bottom", Class = "face bottom" },
                        ],
                    },
                ],
            },
            $$"""
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 800px; }
            .cube { position: absolute; left: 150px; top: 100px; width: 100px; height: 100px; transform-style: preserve-3d; transform: rotateX(-25deg) rotateY(-35deg); }
            .face { position: absolute; left: 0; top: 0; width: 100px; height: 100px; {{extraFaceCss}} }
            .front  { background-color: #ff0000; transform: translateZ(50px); }
            .back   { background-color: #00ff00; transform: rotateY(180deg) translateZ(50px); }
            .right  { background-color: #0000ff; transform: rotateY(90deg) translateZ(50px); }
            .left   { background-color: #ffff00; transform: rotateY(-90deg) translateZ(50px); }
            .top    { background-color: #00ffff; transform: rotateX(90deg) translateZ(50px); }
            .bottom { background-color: #ff00ff; transform: rotateX(-90deg) translateZ(50px); }
            """,
            400, 300);

        // 背面可见：6 个面全部绘制，且背面三面（back / left / bottom）先于正面三面（front / right / top）绘制
        var all = BuildCube("");
        var allLayers = CollectPerspectiveLayers(all.Pipeline.Frame);
        Assert.Equal(6, allLayers.Count);
        var fills = CollectSolidFillColors(all.Pipeline.Frame);
        int iFront = fills.IndexOf(Color.Parse("#ff0000"));
        int iBack = fills.IndexOf(Color.Parse("#00ff00"));
        int iRight = fills.IndexOf(Color.Parse("#0000ff"));
        int iLeft = fills.IndexOf(Color.Parse("#ffff00"));
        int iTop = fills.IndexOf(Color.Parse("#00ffff"));
        int iBottom = fills.IndexOf(Color.Parse("#ff00ff"));
        Assert.True(iBack < iFront, $"back({iBack}) should paint before front({iFront})");
        Assert.True(iLeft < iRight, $"left({iLeft}) should paint before right({iRight})");
        Assert.True(iBottom < iTop, $"bottom({iBottom}) should paint before top({iTop})");

        // 背面隐藏：仅 3 个朝向相机的面被绘制（front / right / top）
        var culled = BuildCube("backface-visibility: hidden;");
        var culledLayers = CollectPerspectiveLayers(culled.Pipeline.Frame);
        Assert.Equal(3, culledLayers.Count);
        var culledFills = CollectSolidFillColors(culled.Pipeline.Frame);
        Assert.Contains(Color.Parse("#ff0000"), culledFills);
        Assert.Contains(Color.Parse("#0000ff"), culledFills);
        Assert.Contains(Color.Parse("#00ffff"), culledFills);
        Assert.DoesNotContain(Color.Parse("#00ff00"), culledFills);
        Assert.DoesNotContain(Color.Parse("#ffff00"), culledFills);
        Assert.DoesNotContain(Color.Parse("#ff00ff"), culledFills);
    }

    [Fact]
    public void Dynamic_parent_perspective_change_invalidates_child_effects_and_switches_fast_path()
    {
        var h = new PipelineHarness(
            new Div { Id = "stage", Class = "stage", Children = [new Div { Id = "card", Class = "card" }] },
            """
            root { background-color: #ffffff; }
            .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 400px; }
            .card { position: absolute; left: 100px; top: 100px; width: 100px; height: 100px; background-color: #ff0000; transform: rotateY(45deg); }
            """,
            400, 300);

        var l400 = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(l400);
        Assert.Equal(MathF.Sin(45f * Deg) / 400f, l400[0].Transform.M14, 5);

        // 动态改父元素 perspective 为 800px：子元素透视矩阵应实时更新
        h.El("stage").SetStyleOverride("perspective", "800px");
        h.Frame();
        var l800 = CollectPerspectiveLayers(h.Pipeline.Frame);
        Assert.Single(l800);
        Assert.Equal(MathF.Sin(45f * Deg) / 800f, l800[0].Transform.M14, 5);

        // 动态改父元素 perspective 为 none：回退 2D 仿射快路径（无 PushPerspectiveLayer）
        h.El("stage").SetStyleOverride("perspective", "none");
        h.Frame();
        Assert.Empty(CollectPerspectiveLayers(h.Pipeline.Frame));
        Assert.Contains(DrawOp.Transform, FrameWalker.Ops(h.Pipeline.Frame));
    }

    [Fact]
    public void Perspective_layer_push_and_pop_are_balanced_with_and_without_layer_tree()
    {
        foreach (bool buildLayerTree in new[] { true, false })
        {
            var h = new PipelineHarness(
                new Div
                {
                    Class = "stage",
                    Children =
                    [
                        new Div
                        {
                            Id = "card", Class = "card",
                            Children = [new Div { Id = "inner", Class = "inner" }],
                        },
                    ],
                },
                """
                root { background-color: #ffffff; }
                .stage { position: absolute; left: 0; top: 0; width: 400px; height: 300px; perspective: 600px; overflow: hidden; }
                .card { position: absolute; left: 80px; top: 80px; width: 140px; height: 100px; background-color: #ff0000;
                        transform: rotateY(40deg); opacity: 0.8; filter: blur(2px); }
                .inner { position: absolute; left: 20px; top: 20px; width: 60px; height: 40px; background-color: #00ff00; }
                """,
                400, 300, deferMount: true);
            h.Pipeline.BuildLayerTree = buildLayerTree;
            h.MountNow();

            int pushes = 0, pops = 0, persp = 0;
            FrameWalker.Walk(h.Pipeline.Frame, (DrawOp op, Point _, ref DisplayListReader _) =>
            {
                if (op == DrawOp.PushLayer) pushes++;
                else if (op == DrawOp.PushPerspectiveLayer) { pushes++; persp++; }
                else if (op == DrawOp.PopLayer) pops++;
            });
            Assert.Equal(1, persp);
            Assert.Equal(pushes, pops);
            Assert.Equal(2, pushes); // 1 PushPerspectiveLayer + 1 inner PushLayer for blur(2px)
        }
    }
}
