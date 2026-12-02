using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Render.Compositing;

namespace AwAUI.Scene.UnitTests;

public class SoftwareCompositorTests
{
    static readonly Color Background = Color.FromRgb(250, 250, 250);
    static readonly Color Red = Color.FromRgb(220, 30, 30);
    static readonly Color Green = Color.FromRgb(30, 180, 60);
    static readonly Color Blue = Color.FromRgb(20, 40, 220);
    static readonly Color Clear = Color.FromRgb(12, 18, 30);

    static readonly DisplayList BackgroundList = TestScene.Fill(new Rect(0, 0, 64, 64), Background);

    static ContentLayer Root(params LayerNode[] children) =>
        new(new LayerId(1), new Rect(0, 0, 64, 64), BackgroundList, children: children);

    static ContentLayer Layer(long id, Rect bounds, DisplayList content, CompositorProps? props = null, RoundRect? clip = null) =>
        new(new LayerId(id), bounds, content, props ?? CompositorProps.Identity, clip);

    static SceneFrame Frame(LayerNode root) => new(1, new PixelSize(64, 64), 1.0, root);

    [Fact]
    public void Composite_matches_flattened_replay_for_translated_layers_with_zero_tolerance()
    {
        var root = Root(
            Layer(2, new Rect(0, 0, 20, 15), TestScene.Fill(new Rect(0, 0, 20, 15), Red),
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(7, 9))),
            Layer(3, new Rect(0, 0, 10, 10), TestScene.Fill(new Rect(0, 0, 10, 10), Blue),
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(40, 2))));
        var frame = Frame(root);

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.False(stats.UsedFlattenFallback);
        Assert.True(differing == 0,
            $"按层合成与压平重放必须逐像素一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Composite_matches_flattened_replay_with_opacity_within_one()
    {
        var root = Root(
            Layer(2, new Rect(0, 0, 24, 18), TestScene.Fill(new Rect(0, 0, 24, 18), Red),
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(8, 6)).WithOpacity(0.5f)),
            Layer(3, new Rect(0, 0, 12, 10), TestScene.Fill(new Rect(0, 0, 12, 10), Green),
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(30, 40)).WithOpacity(0.25f)));
        var frame = Frame(root);

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.False(stats.UsedFlattenFallback);
        Assert.True(maximum <= 1,
            $"带不透明度的合成允许最多 1 的单通道误差；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Cache_is_reused_until_the_content_reference_changes()
    {
        var red = TestScene.Fill(new Rect(0, 0, 10, 10), Red);
        var blue = TestScene.Fill(new Rect(0, 0, 10, 10), Blue);
        var placed = CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(5, 5));
        var frameRed = Frame(Root(Layer(2, new Rect(0, 0, 10, 10), red, placed)));

        using var compositor = new SoftwareCompositor();

        var first = TestScene.Composite(compositor, frameRed, Clear, out var firstStats);
        Assert.True(firstStats.LayersRasterized >= 2, "根层与子层都应光栅化");
        Assert.True(compositor.CachedLayerCount >= 2);

        var second = TestScene.Composite(compositor, frameRed, Clear, out var secondStats);
        Assert.Equal(0, secondStats.LayersRasterized);
        Assert.True(secondStats.CacheHits >= 2);
        var (secondDiff, _) = TestScene.Compare(first, second);
        Assert.Equal(0, secondDiff);

        var frameBlue = Frame(Root(Layer(2, new Rect(0, 0, 10, 10), blue, placed)));
        var third = TestScene.Composite(compositor, frameBlue, Clear, out var thirdStats);
        Assert.Equal(1, thirdStats.LayersRasterized);
        Assert.True(thirdStats.CacheHits >= 1, "根层内容未变，应命中缓存");

        int offset = (7 * 64 + 7) * 4;
        Assert.Equal(Blue.R, third[offset] / 255f, 5);
        Assert.Equal(Blue.G, third[offset + 1] / 255f, 5);
        Assert.Equal(Blue.B, third[offset + 2] / 255f, 5);
    }

    [Fact]
    public void Reusing_a_layer_id_with_new_content_invalidates_the_cached_bitmap()
    {
        var placed = CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(20, 20));
        var redFrame = Frame(Root(Layer(7, new Rect(0, 0, 16, 16), TestScene.Fill(new Rect(0, 0, 16, 16), Red), placed)));
        var blueFrame = Frame(Root(Layer(7, new Rect(0, 0, 16, 16), TestScene.Fill(new Rect(0, 0, 16, 16), Blue), placed)));

        using var compositor = new SoftwareCompositor();
        var red = TestScene.Composite(compositor, redFrame, Clear, out _);
        var blue = TestScene.Composite(compositor, blueFrame, Clear, out var stats);

        Assert.Equal(1, stats.LayersRasterized);
        int offset = (25 * 64 + 25) * 4;
        Assert.Equal(220, red[offset]);
        Assert.Equal(220, blue[offset + 2]);
        Assert.Equal(20, blue[offset]);
    }

    [Fact]
    public void Large_content_is_tiled_and_reuses_tiles_across_frames()
    {
        var clip = new RoundRect(new Rect(0, 0, 64, 64), 0f);
        var content = TestScene.Fill(new Rect(0, 0, 2000, 1000), Red);
        var large = Layer(2, new Rect(0, 0, 2000, 1000), content, CompositorProps.Identity, clip);
        var frame = Frame(Root(large));

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var firstStats);

        Assert.True(firstStats.TilesRasterized > 0, "大层内容应切瓦片光栅化");
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);
        Assert.True(maximum <= 1,
            $"瓦片合成允许最多 1 的单通道误差；实际有 {differing} 个通道不同，最大差值 {maximum}。");

        TestScene.Composite(compositor, frame, Clear, out var secondStats);
        Assert.Equal(0, secondStats.TilesRasterized);
        Assert.True(secondStats.CacheHits > 0);
    }

    [Fact]
    public void Missing_tiles_use_low_resolution_placeholder_instead_of_transparent_holes()
    {
        var clip = new RoundRect(new Rect(0, 0, 64, 64), 0f);
        var content = TestScene.Fill(new Rect(0, 0, 2000, 1000), Red);
        var large = Layer(2, new Rect(0, 0, 2000, 1000), content, CompositorProps.Identity, clip);
        var frame = Frame(Root(large));
        var options = new CompositorOptions
        {
            TileSize = 16,
            PreRenderTiles = 0,
            MaxTilesPerFrame = 2,
        };

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor(options);
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);

        Assert.Equal(2, stats.TilesRasterized);
        Assert.True(stats.TilesMissing > 0, "测试必须真的耗尽瓦片预算");
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);
        Assert.True(differing == 0,
            $"纯色内容下低分辨率占位也必须与精确瓦片一致；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Scroll_offset_shifts_the_layer_content_and_matches_flattened_replay()
    {
        var content = TestScene.Fill(new Rect(0, 0, 12, 10), Red);
        var scrolled = Layer(2, new Rect(0, 0, 12, 10), content,
            CompositorProps.Identity.WithScrollOffset(new Point(3, 4)));
        var frame = Frame(Root(scrolled));

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out _);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.True(differing == 0,
            $"滚动偏移合成必须与压平重放逐像素一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Rounded_clip_is_applied_when_compositing()
    {
        var clip = new RoundRect(new Rect(0, 0, 30, 30), 8f);
        var child = Layer(2, new Rect(0, 0, 30, 30), TestScene.Fill(new Rect(0, 0, 30, 30), Red),
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(10, 10)), clip);
        var frame = Frame(Root(child));

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.False(stats.UsedFlattenFallback);
        Assert.True(maximum <= 1,
            $"圆角裁剪合成允许最多 1 的单通道误差；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Unsupported_transform_falls_back_to_flattened_replay()
    {
        var rotated = Layer(2, new Rect(0, 0, 20, 10), TestScene.Fill(new Rect(0, 0, 20, 10), Red),
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateRotation(0.3f, new Vector2(20, 10))));
        var frame = Frame(Root(rotated));

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);

        Assert.True(stats.UsedFlattenFallback);
        var (differing, _) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);
        Assert.Equal(0, differing);
    }

    [Fact]
    public void Child_content_outside_the_parent_bounds_is_composited_like_flattened_replay()
    {
        // Bounds 只是内容范围，不是裁剪：子层放在父层 Bounds 之外时，父层组位图必须覆盖它。
        var child = Layer(2, new Rect(0, 0, 20, 20), TestScene.Fill(new Rect(0, 0, 20, 20), Red),
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(50, 50)));
        var root = new ContentLayer(new LayerId(1), new Rect(0, 0, 64, 64), BackgroundList, children: new[] { child });
        var frame = new SceneFrame(1, new PixelSize(128, 128), 1.0, root);

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.False(stats.UsedFlattenFallback);
        Assert.True(differing == 0,
            $"超出父层 Bounds 的子层内容必须与压平重放逐像素一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Own_content_outside_the_layer_bounds_is_composited_like_flattened_replay()
    {
        // 自身内容的包围盒超出 LayerNode.Bounds 时同样不能被组位图截断。
        var root = new ContentLayer(new LayerId(1), new Rect(0, 0, 64, 64),
            TestScene.Fill(new Rect(50, 50, 20, 20), Red));
        var frame = new SceneFrame(1, new PixelSize(128, 128), 1.0, root);

        using var reference = TestScene.RenderFlattened(frame, Clear);
        using var compositor = new SoftwareCompositor();
        var actual = TestScene.Composite(compositor, frame, Clear, out var stats);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), actual);

        Assert.False(stats.UsedFlattenFallback);
        Assert.True(differing == 0,
            $"超出层 Bounds 的自身内容必须与压平重放逐像素一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Bgra8888_target_keeps_channel_order()
    {
        var frame = Frame(Root(Layer(2, new Rect(0, 0, 20, 20), TestScene.Fill(new Rect(0, 0, 20, 20), Red),
            CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(10, 10)))));

        using var compositor = new SoftwareCompositor();
        using var bgra = new Bitmap(new PixelSize(64, 64), PixelFormat.Bgra8888);
        var stats = compositor.Composite(frame, bgra, Clear);
        Assert.False(stats.UsedFlattenFallback);

        // 不透明红：任何通道顺序下都必须读回红色，而不是红蓝互换。
        var pixel = bgra.GetPixel(15, 15);
        Assert.InRange((int)Math.Round(pixel.R * 255), 219, 221);
        Assert.InRange((int)Math.Round(pixel.G * 255), 29, 31);
        Assert.InRange((int)Math.Round(pixel.B * 255), 29, 31);

        // 同一帧写入 Rgba8888 与 Bgra8888 目标必须逐通道一致，也应与压平重放一致。
        using var rgba = new Bitmap(new PixelSize(64, 64));
        compositor.Composite(frame, rgba, Clear);
        var (crossFormat, crossMax) = TestScene.Compare(rgba.ToRgbaUnpremultiplied(), bgra.ToRgbaUnpremultiplied());
        Assert.True(crossFormat == 0,
            $"Rgba8888 与 Bgra8888 目标的像素必须一致；实际有 {crossFormat} 个通道不同，最大差值 {crossMax}。");

        using var reference = TestScene.RenderFlattened(frame, Clear);
        var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), bgra.ToRgbaUnpremultiplied());
        Assert.True(differing == 0,
            $"Bgra8888 目标必须与压平重放逐像素一致（容差 0）；实际有 {differing} 个通道不同，最大差值 {maximum}。");
    }

    [Fact]
    public void Layers_that_leave_the_scene_are_evicted_from_the_cache()
    {
        using var compositor = new SoftwareCompositor();
        var childContent = TestScene.Fill(new Rect(0, 0, 8, 8), Red);
        var placed = CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(4, 4));

        // 模拟虚拟列表 / 标签页切换：每帧都有一个全新的子层 LayerId。
        for (long i = 0; i < 500; i++)
        {
            var root = new ContentLayer(new LayerId(1), new Rect(0, 0, 64, 64), BackgroundList,
                children: new[] { Layer(1000 + i, new Rect(0, 0, 8, 8), childContent, placed) });
            TestScene.Composite(compositor, Frame(root), Clear, out _);
        }

        // 最后一帧不再包含这些子层：离开场景的缓存必须被淘汰，只留下根层。
        TestScene.Composite(compositor, Frame(Root()), Clear, out _);

        Assert.True(compositor.CachedLayerCount <= 2,
            $"离开场景的层缓存必须淘汰；实际仍缓存 {compositor.CachedLayerCount} 层。");
        Assert.True(compositor.CachedBytes <= 64 * 64 * 4 * 2,
            $"离开场景的层位图必须释放；实际仍占用 {compositor.CachedBytes} 字节。");
    }

    [Fact]
    public void SoftwareRenderBackend_scene_target_matches_flattened_across_updates_and_scroll()
    {
        using var backend = new AwAUI.Render.SoftwareRenderBackend();
        Assert.True(backend.Capabilities.HasFlag(BackendCapabilities.RetainedLayers));
        using var target = (AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(64, 64), 1.0);
        var sceneTarget = target.GetFeature<SceneRenderTarget>();
        Assert.NotNull(sceneTarget);

        var childContent = TestScene.Fill(new Rect(0, 0, 24, 24), Red);
        for (int step = 0; step < 3; step++)
        {
            var scroll = new Point(step * 2, step * 3);
            var child = Layer(2, new Rect(0, 0, 24, 24), childContent,
                CompositorProps.Identity.WithTransform(Matrix3x2.CreateTranslation(12, 10)).WithScrollOffset(scroll),
                new RoundRect(new Rect(0, 0, 20, 20), 0f));
            var frame = new SceneFrame(step + 1, new PixelSize(64, 64), 1.0, Root(child));

            sceneTarget!.RenderScene(frame, new RenderOptions(Clear));

            using var reference = TestScene.RenderFlattened(frame, Clear);
            var (differing, maximum) = TestScene.Compare(reference.ToRgbaUnpremultiplied(), target.Bitmap.ToRgbaUnpremultiplied());
            Assert.True(differing == 0,
                $"SoftwareRenderBackend.RenderScene 第 {step} 帧必须与压平重放逐像素一致；实际 {differing} 处不同，最大差值 {maximum}。");
        }
    }
}
