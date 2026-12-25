using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 回归测试（Issue #254）：
/// 1) <see cref="DrawingSurface"/> 在 <c>ClipToBounds = false</c> 下越界绘制（声明或未声明 <see cref="DrawingSurface.PaintOverflow"/>）
///    在 <see cref="UIHost.PartialRaster"/> 局部重绘下移动、缩放、隐藏均无拖影残留；
/// 2) 大 blur 值 CSS <c>box-shadow</c>（块级与行内）在 <see cref="UIHost.PartialRaster"/> 局部重绘下移动与隐藏均无边缘残留。
/// </summary>
public sealed partial class DrawingSurfacePartialRasterTests
{
    const string BaseCss = ":root { background-color: #f8fafc; }";

    static (HeadlessPlatform Platform, UIHost Host, HeadlessWindow Window) CreateHost(
        Component root,
        string css = BaseCss,
        float width = 420,
        float height = 300,
        float scale = 1f,
        bool partialRaster = true)
    {
        var platform = new HeadlessPlatform { DefaultScale = scale };
        var host = AwApp.CreateHost(
            platform,
            new WindowOptions { Size = new Size(width, height) },
            new SoftwareRenderBackend(),
            new TestTextEngine(),
            root,
            StyleSheet.Parse(css));
        host.Pipeline.IncrementalPaint = partialRaster;
        host.PartialRaster = partialRaster;
        return (platform, host, (HeadlessWindow)host.Window);
    }

    static void AssertFramebuffersEqual(HeadlessWindow actual, HeadlessWindow expected, string step)
    {
        var a = actual.Framebuffer!.ToRgbaUnpremultiplied();
        var e = expected.Framebuffer!.ToRgbaUnpremultiplied();
        if (a.AsSpan().SequenceEqual(e)) return;

        int w = actual.Framebuffer.Width;
        int diffCount = 0;
        int firstX = -1, firstY = -1;
        string firstDetail = "";
        for (int i = 0; i < a.Length; i += 4)
        {
            if (a[i] == e[i] && a[i + 1] == e[i + 1] && a[i + 2] == e[i + 2] && a[i + 3] == e[i + 3]) continue;
            diffCount++;
            if (firstX < 0)
            {
                int px = i / 4;
                firstX = px % w;
                firstY = px / w;
                firstDetail = $"first diff at ({firstX},{firstY}): actual=({a[i]},{a[i + 1]},{a[i + 2]},{a[i + 3]}) expected=({e[i]},{e[i + 1]},{e[i + 2]},{e[i + 3]})";
            }
        }
        Assert.Fail($"[{step}] PartialRaster framebuffer diverged from full render ({diffCount} pixels; {firstDetail}).");
    }

    sealed partial class MovingShadowSurface : Component
    {
        public readonly State<float> Left = new(40f);
        public readonly State<bool> Visible = new(true);
        public Thickness Overflow { get; init; }
        public bool ClipToBounds { get; init; }
        public int PaintCount { get; private set; }
        public readonly Ref<Element> SurfaceRef = new();
        readonly Action<DrawingSurfacePaintContext> _draw;

        public MovingShadowSurface()
        {
            _draw = ctx =>
            {
                PaintCount++;
                var rr = new RoundRect(ctx.ContentBox, 12f);
                ctx.DrawingContext.DrawBoxShadow(rr, new BoxShadow(0f, 10f, 28f, 4f, Color.FromRgba(0, 0, 0, 180)));
                ctx.DrawingContext.FillRoundRect(rr, Color.FromRgb(59, 130, 246));
            };
        }

        protected override Node Build()
        {
            string display = Visible.Value ? "block" : "none";
            return new Div
            {
                Style = "position: relative; width: 420px; height: 300px;",
                Children =
                [
                    new DrawingSurface
                    {
                        Id = "card",
                        Ref = SurfaceRef,
                        ClipToBounds = ClipToBounds,
                        PaintOverflow = Overflow,
                        Style = $"display: {display}; position: absolute; left: {Left.Value}px; top: 60px; width: 80px; height: 80px;",
                        Draw = _draw,
                    },
                ],
            };
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void DrawingSurface_unclipped_shadow_moving_under_PartialRaster_leaves_no_trails_and_matches_full_render(float scale)
    {
        // Issue #254 复现：ClipToBounds = false 且未声明 PaintOverflow，绘制越界外阴影并逐帧平移与隐藏
        var incComp = new MovingShadowSurface { ClipToBounds = false };
        var refComp = new MovingShadowSurface { ClipToBounds = false };

        var (incPlat, incHost, incWin) = CreateHost(incComp, scale: scale, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, scale: scale, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        AssertFramebuffersEqual(incWin, refWin, "frame 1 initial");
        Assert.Equal(1, incComp.PaintCount);

        foreach (float x in new[] { 96f, 168f, 240f, 120f })
        {
            incComp.Left.Value = x;
            refComp.Left.Value = x;
            incPlat.RunFrame();
            refPlat.RunFrame();

            Assert.NotNull(incHost.LastDamage);
            AssertFramebuffersEqual(incWin, refWin, $"move to x={x}");
        }

        // 隐藏元素后，阴影与主体均应彻底清除
        incComp.Visible.Value = false;
        refComp.Visible.Value = false;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "hidden");
    }

    sealed partial class MovingParentShadowSurface : Component
    {
        public readonly State<float> Left = new(70f);
        public Thickness Overflow { get; init; }
        public bool ClipToBounds { get; init; }
        public int PaintCount { get; private set; }
        readonly Action<DrawingSurfacePaintContext> _draw;

        public MovingParentShadowSurface()
        {
            _draw = ctx =>
            {
                PaintCount++;
                var rr = new RoundRect(ctx.ContentBox, 12f);
                ctx.DrawingContext.DrawBoxShadow(rr, new BoxShadow(0f, 10f, 28f, 4f, Color.FromRgba(0, 0, 0, 180)));
                ctx.DrawingContext.FillRoundRect(rr, Color.FromRgb(59, 130, 246));
            };
        }

        protected override Node Build() => new Div
        {
            Style = "position: relative; width: 420px; height: 300px;",
            Children =
            [
                new Div
                {
                    Id = "mover",
                    Style = $"position: absolute; left: {Left.Value}px; top: 60px;",
                    Children =
                    [
                        new DrawingSurface
                        {
                            Id = "card",
                            ClipToBounds = ClipToBounds,
                            PaintOverflow = Overflow,
                            Style = "width: 80px; height: 80px;",
                            Draw = _draw,
                        },
                    ],
                },
            ],
        };
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawingSurface_cached_unit_reused_when_ancestor_moves_preserves_overflow_and_leaves_no_trails(bool declareOverflow)
    {
        var overflow = declareOverflow ? new Thickness(56, 48, 56, 68) : Thickness.Zero;
        var incComp = new MovingParentShadowSurface { ClipToBounds = false, Overflow = overflow };
        var refComp = new MovingParentShadowSurface { ClipToBounds = false, Overflow = overflow };

        var (incPlat, incHost, incWin) = CreateHost(incComp, scale: 1f, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, scale: 1f, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.Equal(1, incComp.PaintCount);
        AssertFramebuffersEqual(incWin, refWin, "parent initial");

        foreach (float x in new[] { 140f, 240f, 90f })
        {
            incComp.Left.Value = x;
            refComp.Left.Value = x;
            incPlat.RunFrame();
            refPlat.RunFrame();

            Assert.NotNull(incHost.LastDamage);
            // 仅父容器平移时，DrawingSurface 单元缓存保持命中（Draw 不重复执行），但观测/声明的溢出墨迹仍完整覆盖新旧阴影
            Assert.Equal(1, incComp.PaintCount);
            AssertFramebuffersEqual(incWin, refWin, $"parent moved to x={x}");
        }
    }

    [Fact]
    public void DrawingSurface_declared_PaintOverflow_prevents_trails_and_prevents_first_frame_offscreen_culling()
    {
        // 1. 声明 PaintOverflow 路径：逐帧平移无拖影且匹配全量光栅化
        var declared = new Thickness(56, 48, 56, 68);
        var incComp = new MovingShadowSurface { ClipToBounds = false, Overflow = declared };
        var refComp = new MovingShadowSurface { ClipToBounds = false, Overflow = declared };

        var (incPlat, incHost, incWin) = CreateHost(incComp, scale: 1f, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, scale: 1f, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        var el = Assert.IsType<DrawingSurfaceElement>(incComp.SurfaceRef.Current);
        Assert.Equal(declared, el.PaintOverflow);
        AssertFramebuffersEqual(incWin, refWin, "declared initial");

        incComp.Left.Value = 200f;
        refComp.Left.Value = 200f;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "declared moved");

        // 2. 元素本体位于视口外（x = -90..-30），但 PaintOverflow.Right = 60 伸入视口 [0, 30]：首帧不应被视口剔除
        int drawn = 0;
        var offscreenRoot = new Lambda
        {
            Render = () => new Div
            {
                Style = "position: relative; width: 200px; height: 120px;",
                Children =
                [
                    new DrawingSurface
                    {
                        Id = "offscreen",
                        ClipToBounds = false,
                        PaintOverflow = new Thickness(0, 0, 60, 0),
                        Style = "position: absolute; left: -90px; top: 20px; width: 60px; height: 60px;",
                        Draw = ctx =>
                        {
                            drawn++;
                            // 向内容盒右侧越界绘制 50px 红色矩形，落入视口 x ∈ [0, 20]
                            ctx.DrawingContext.FillRect(new Rect(ctx.ContentBox.Right, 0, 50, 60), Color.FromRgb(220, 38, 38));
                        },
                    },
                ],
            },
        };
        var (offPlat, _, offWin) = CreateHost(offscreenRoot, width: 200, height: 120, scale: 1f, partialRaster: true);
        offPlat.RunFrame();
        Assert.Equal(1, drawn);
        var px = offWin.Framebuffer!.GetPixel(10, 40);
        Assert.True(px.R > 0.8f && px.G < 0.25f, $"Expected overflowing red rect visible in viewport, got {px}");
    }

    sealed partial class DynamicOverflowSurface : Component
    {
        public readonly State<int> Mode = new(0);

        protected override Node Build()
        {
            int mode = Mode.Value;
            return new Div
            {
                Style = "position: relative; width: 320px; height: 220px;",
                Children =
                [
                    new DrawingSurface
                    {
                        Id = "dyn",
                        ClipToBounds = false,
                        PaintVersion = mode,
                        Style = "position: absolute; left: 100px; top: 70px; width: 80px; height: 60px;",
                        Draw = ctx =>
                        {
                            ctx.DrawingContext.FillRect(ctx.ContentBox, Color.FromRgb(30, 64, 175));
                            if (mode == 1)
                            {
                                // 越界聚焦环 + Translate 越界装饰
                                ctx.DrawingContext.StrokeRoundRect(
                                    new RoundRect(ctx.ContentBox.Inflate(14f), 8f),
                                    Color.FromRgb(234, 88, 12),
                                    new Stroke(4f));
                                ctx.DrawingContext.Save();
                                ctx.DrawingContext.Translate(-36f, -28f);
                                ctx.DrawingContext.FillRect(new Rect(0, 0, 24, 20), Color.FromRgb(22, 163, 74));
                                ctx.DrawingContext.Restore();
                            }
                        },
                    },
                ],
            };
        }
    }

    [Fact]
    public void DrawingSurface_unclipped_overflow_growth_and_shrink_updates_damage_on_the_same_frame()
    {
        var incComp = new DynamicOverflowSurface();
        var refComp = new DynamicOverflowSurface();

        var (incPlat, incHost, incWin) = CreateHost(incComp, width: 320, height: 220, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, width: 320, height: 220, partialRaster: false);

        // Frame 1: 无溢出
        incPlat.RunFrame();
        refPlat.RunFrame();
        AssertFramebuffersEqual(incWin, refWin, "mode 0 initial");

        // Frame 2: 动态长出越界聚焦环与 Translate 装饰 —— 当帧 PartialRaster 不应裁剪新溢出内容
        incComp.Mode.Value = 1;
        refComp.Mode.Value = 1;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "mode 1 grew overflow");

        // Frame 3: 缩回无溢出 —— 旧的聚焦环与越界装饰应彻底擦除无残留
        incComp.Mode.Value = 0;
        refComp.Mode.Value = 0;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "mode 0 shrunk overflow");
    }

    sealed partial class OpacityParentSurface : Component
    {
        public readonly State<float> Left = new(50f);

        protected override Node Build() => new Div
        {
            Style = "position: relative; width: 360px; height: 240px;",
            Children =
            [
                new Div
                {
                    Id = "layer",
                    Style = $"position: absolute; left: {Left.Value}px; top: 60px; opacity: 0.75;",
                    Children =
                    [
                        new DrawingSurface
                        {
                            Id = "surf",
                            ClipToBounds = false,
                            Style = "width: 70px; height: 70px;",
                            Draw = ctx =>
                            {
                                var rr = new RoundRect(ctx.ContentBox, 10f);
                                ctx.DrawingContext.DrawBoxShadow(rr, new BoxShadow(0f, 8f, 20f, 2f, Color.FromRgba(0, 0, 0, 200)));
                                ctx.DrawingContext.FillRoundRect(rr, Color.FromRgb(16, 185, 129));
                            },
                        },
                    ],
                },
            ],
        };
    }

    [Fact]
    public void DrawingSurface_unclipped_inside_opacity_layer_is_not_clipped_and_leaves_no_trails()
    {
        var incComp = new OpacityParentSurface();
        var refComp = new OpacityParentSurface();

        var (incPlat, incHost, incWin) = CreateHost(incComp, width: 360, height: 240, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, width: 360, height: 240, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        AssertFramebuffersEqual(incWin, refWin, "opacity layer initial");

        incComp.Left.Value = 160f;
        refComp.Left.Value = 160f;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "opacity layer moved");
    }

    [Fact]
    public void DrawingSurface_ClipToBounds_true_ignores_PaintOverflow_and_preserves_cache()
    {
        var comp = new MovingParentShadowSurface { ClipToBounds = true, Overflow = new Thickness(60) };
        var refComp = new MovingParentShadowSurface { ClipToBounds = true, Overflow = new Thickness(60) };

        var (incPlat, incHost, incWin) = CreateHost(comp, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        var box = incHost.Root.RootElement.ById("card").Render!;
        Assert.Equal(box.Border, box.Ink);
        AssertFramebuffersEqual(incWin, refWin, "clipped initial");

        comp.Left.Value = 150f;
        refComp.Left.Value = 150f;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.Equal(1, comp.PaintCount);
        AssertFramebuffersEqual(incWin, refWin, "clipped moved");
    }

    sealed partial class LargeBlurCssShadowComponent : Component
    {
        public readonly State<float> Left = new(90f);
        public readonly State<bool> Visible = new(true);

        protected override Node Build()
        {
            string display = Visible.Value ? "block" : "none";
            return new Div
            {
                Style = "position: relative; width: 460px; height: 320px;",
                Children =
                [
                    new Div
                    {
                        Id = "shadow-box",
                        Style = $"display: {display}; position: absolute; left: {Left.Value}px; top: 90px; width: 70px; height: 70px; border-radius: 12px; background-color: #ffffff; box-shadow: 0 8px 64px 0 rgba(0, 0, 0, 0.85);",
                    },
                ],
            };
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void Large_blur_css_box_shadow_moving_and_hiding_under_PartialRaster_leaves_no_trails(float scale)
    {
        // blur = 64px 时 ShadowRasterizer 外扩 ceil(64 * 1.5) + 1 = 97px（原公式仅按 64px 算，缺口 33px）
        var incComp = new LargeBlurCssShadowComponent();
        var refComp = new LargeBlurCssShadowComponent();

        var (incPlat, incHost, incWin) = CreateHost(incComp, width: 460, height: 320, scale: scale, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, width: 460, height: 320, scale: scale, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        AssertFramebuffersEqual(incWin, refWin, "large blur initial");

        foreach (float x in new[] { 170f, 270f, 110f })
        {
            incComp.Left.Value = x;
            refComp.Left.Value = x;
            incPlat.RunFrame();
            refPlat.RunFrame();
            Assert.NotNull(incHost.LastDamage);
            AssertFramebuffersEqual(incWin, refWin, $"large blur moved to x={x}");
        }

        incComp.Visible.Value = false;
        refComp.Visible.Value = false;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "large blur hidden");
    }

    sealed partial class LargeBlurInlineShadowComponent : Component
    {
        public readonly State<bool> Active = new(true);

        protected override Node Build() => new Div
        {
            Style = "padding: 80px; width: 320px; height: 220px;",
            Children =
            [
                new Span
                {
                    Style = Active.Value
                        ? "background-color: #ffffff; padding: 4px 8px; box-shadow: 0 4px 48px 0 rgba(0, 0, 0, 0.8);"
                        : "background-color: #ffffff; padding: 4px 8px;",
                    Children = ["Inline shadow"],
                },
            ],
        };
    }

    [Fact]
    public void Large_blur_inline_box_shadow_toggle_under_PartialRaster_leaves_no_trails()
    {
        var incComp = new LargeBlurInlineShadowComponent();
        var refComp = new LargeBlurInlineShadowComponent();

        var (incPlat, incHost, incWin) = CreateHost(incComp, width: 320, height: 220, scale: 1f, partialRaster: true);
        var (refPlat, _, refWin) = CreateHost(refComp, width: 320, height: 220, scale: 1f, partialRaster: false);

        incPlat.RunFrame();
        refPlat.RunFrame();
        AssertFramebuffersEqual(incWin, refWin, "inline shadow initial");

        incComp.Active.Value = false;
        refComp.Active.Value = false;
        incPlat.RunFrame();
        refPlat.RunFrame();
        Assert.NotNull(incHost.LastDamage);
        AssertFramebuffersEqual(incWin, refWin, "inline shadow removed");
    }
}
