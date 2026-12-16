using AwAUI.Graphics;
using AwAUI.Render.Compositing;
using AwAUI.Scene;

namespace AwAUI.RenderTests;

public class RetainedBitmapTests
{
    static readonly Color Red = Color.FromRgb(255, 0, 0);
    static readonly Color Blue = Color.FromRgb(0, 0, 255);

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Bitmap_changes_refresh_cached_pixels_once(bool nested, bool tiled)
    {
        using var bitmap = new Bitmap(new PixelSize(8, 8));
        bitmap.Clear(Red);
        var bounds = new Rect(0, 0, 80, 80);
        using var dc = new DrawingContext();
        dc.DrawImage(bitmap, bounds);
        var content = dc.Finish();
        if (nested)
        {
            using var parent = new DrawingContext();
            parent.DrawDisplayList(content);
            content = parent.Finish();
        }
        var size = new PixelSize(16, 16);
        var layer = new ContentLayer(new LayerId(1), bounds, content, clip: tiled ? new RoundRect(new Rect(0, 0, 16, 16), 0) : null);
        var frame = new SceneFrame(1, size, 1, layer);
        using var compositor = new SoftwareCompositor(new CompositorOptions
        {
            EnableTiling = tiled, TileSize = 16, TilingThresholdPixels = 1, TilingViewportFactor = 1, PreRenderTiles = 0,
        });
        using var output = new Bitmap(size);
        compositor.Composite(frame, output);
        Assert.Equal(255, output.GetRow(4)[4 * 4]);
        Assert.True(compositor.Composite(frame, output).CacheHits > 0);
        ulong hash = content.ContentHash;
        bitmap.Clear(Blue);
        bitmap.Invalidate();
        var changed = compositor.Composite(frame, output);
        Assert.Equal(255, output.GetRow(4)[4 * 4 + 2]);
        Assert.Equal(0, output.GetRow(4)[4 * 4]);
        Assert.True(tiled ? changed.TilesRasterized > 0 : changed.LayersRasterized == 1);
        var stable = compositor.Composite(frame, output);
        Assert.True(stable.CacheHits > 0);
        Assert.Equal(0, stable.LayersRasterized + stable.TilesRasterized);
        Assert.Equal(hash, content.ContentHash);
    }

    [Theory]
    [InlineData(PixelFormat.Rgba8888, 3)]
    [InlineData(PixelFormat.Bgra8888, 16)]
    [InlineData(PixelFormat.Rgba8888, 19)]
    public void Cached_group_rechecks_alpha_including_the_last_pixel_after_invalidation(PixelFormat format, int width)
    {
        var size = new PixelSize(width, 5);
        var bounds = new Rect(0, 0, width, 5);
        using var image = new Bitmap(size);
        image.Clear(Red);
        using var dc = new DrawingContext();
        dc.DrawImage(image, bounds);
        using var top = new DrawingContext();
        top.FillRect(new Rect(0, 0, 1, 1), Blue);
        var child = new ContentLayer(new LayerId(2), bounds, top.Finish());
        var root = new ContentLayer(new LayerId(1), bounds, dc.Finish(), children: [child]);
        var frame = new SceneFrame(1, size, 1, root);
        using var compositor = new SoftwareCompositor();
        using var output = new Bitmap(size, format);
        var initial = compositor.Composite(frame, output, Color.White);
        var cached = compositor.Composite(frame, output, Color.White);
        Assert.Equal(2, initial.LayersRasterized);
        Assert.Equal(2, cached.CacheHits);
        Assert.Equal(Red, output.GetPixel(width - 1, 4));

        // 只修改最后一行最后一个像素，验证向量块和尾部都参与不透明性判断。
        var pixel = image.GetRow(4)[^4..];
        pixel[0] = pixel[3] = 128;
        image.Invalidate();
        var damage = new PixelRect(width - 1, 4, 1, 1);
        var changed = compositor.Composite(frame, output, new RenderOptions(Color.White, damage: damage));
        Assert.Equal(1, changed.LayersRasterized);
        Assert.Equal(2, cached.CacheHits);
        Assert.Equal(Blue, output.GetPixel(0, 0));
        Assert.Equal(Red, output.GetPixel(width - 2, 4));
        Assert.Equal(Color.FromRgb(255, 127, 127), output.GetPixel(width - 1, 4));
    }

    [Theory]
    [InlineData(PixelFormat.Rgba8888)]
    [InlineData(PixelFormat.Bgra8888)]
    public void Opaque_group_preserves_clipping_and_children_across_partial_redraws(PixelFormat format)
    {
        var size = new PixelSize(41, 21);
        var bounds = new Rect(0, 0, 41, 21);
        using var dc = new DrawingContext();
        dc.FillRect(bounds, Red);
        using var top = new DrawingContext();
        top.FillRect(new Rect(7, 4, 14, 10), Blue);
        var child = new ContentLayer(new LayerId(2), bounds, top.Finish(), CompositorProps.Identity.WithOpacity(0.5f));
        var root = new ContentLayer(new LayerId(1), bounds, dc.Finish(), children: [child]);
        using var output = new Bitmap(size, format);
        using var compositor = new SoftwareCompositor();
        var frame = new SceneFrame(1, size, 1, root);
        compositor.Composite(frame, output, Color.White);
        output.Clear(Color.White);
        var damage = new PixelRect(4, 3, 27, 16);
        var options = new RenderOptions(Color.White, damage: damage);
        compositor.Composite(frame, output, options);
        Assert.Equal(Color.White, output.GetPixel(3, 3));
        Assert.Equal(Red, output.GetPixel(4, 3));
        Assert.Equal(Color.FromRgb(128, 0, 128), output.GetPixel(10, 8));
        Assert.Equal(Red, output.GetPixel(30, 18));
        Assert.Equal(Color.White, output.GetPixel(31, 18));
    }

    [Fact]
    public void Changing_tile_size_rebuilds_the_grid_without_leaving_holes()
    {
        using var dc = new DrawingContext();
        var bounds = new Rect(0, 0, 192, 192);
        dc.FillRect(bounds, Blue);
        var size = new PixelSize(48, 48);
        var layer = new ContentLayer(new LayerId(1), bounds, dc.Finish(), clip: new RoundRect(new Rect(0, 0, 48, 48), 0));
        var frame = new SceneFrame(1, size, 1, layer);
        var options = new CompositorOptions { TileSize = 16, TilingThresholdPixels = 1, TilingViewportFactor = 1, PreRenderTiles = 0 };
        using var compositor = new SoftwareCompositor(options);
        using var output = new Bitmap(size);
        compositor.Composite(frame, output);
        var expected = output.ToRgbaUnpremultiplied();
        options.TileSize = 32;
        var resized = compositor.Composite(frame, output);
        Assert.True(resized.TilesRasterized > 0);
        Assert.True(expected.AsSpan().SequenceEqual(output.ToRgbaUnpremultiplied()));
        Assert.Equal(0, compositor.Composite(frame, output).TilesRasterized);
    }

    [Fact]
    public void An_unused_image_in_a_shared_resource_table_does_not_invalidate_a_slice()
    {
        using var first = new Bitmap(new PixelSize(4, 4));
        using var other = new Bitmap(new PixelSize(4, 4));
        using var dc = new DrawingContext();
        var rect = new Rect(0, 0, 4, 4);
        dc.DrawImage(first, rect);
        int end = dc.CommandByteLength;
        dc.DrawImage(other, rect);
        var slice = DisplayListSlicing.Slice(dc.Finish(), 0, end);
        var frame = new SceneFrame(1, first.Size, 1, new ContentLayer(new LayerId(1), rect, slice));
        using var compositor = new SoftwareCompositor();
        using var target = new Bitmap(first.Size);
        compositor.Composite(frame, target);
        other.Clear(Blue);
        Assert.Equal(1, compositor.Composite(frame, target).CacheHits);
        first.Clear(Red);
        Assert.Equal(1, compositor.Composite(frame, target).LayersRasterized);
        Assert.Equal(255, target.GetRow(1)[4]);
    }

    [Theory]
    [InlineData(PixelFormat.Bgra8888, false)]
    [InlineData(PixelFormat.Rgba8888, true)]
    public void Partial_composite_preserves_group_opacity_and_pixels_outside_damage(PixelFormat format, bool transparent)
    {
        var bounds = new Rect(0, 0, 32, 32);
        var size = new PixelSize(32, 32);
        using var dc = new DrawingContext();
        dc.FillRect(bounds, Red);
        using var top = new DrawingContext();
        top.FillRect(new Rect(8, 4, 14, 18), Blue);
        var child = new ContentLayer(new LayerId(2), bounds, top.Finish(), CompositorProps.Identity.WithOpacity(0.5f));
        var root = new ContentLayer(new LayerId(1), bounds, dc.Finish(),
            CompositorProps.Identity.WithOpacity(transparent ? 1 : 0.5f), children: [child]);
        var frame = new SceneFrame(1, size, 1, root);
        using var compositor = new SoftwareCompositor();
        using var output = new Bitmap(size, format);
        var clear = transparent ? Color.Transparent : Color.White;
        compositor.Composite(frame, output, clear);
        var expected = output.ToRgbaUnpremultiplied();
        output.Clear(Blue);
        var previous = output.ToRgbaUnpremultiplied();
        var damage = new PixelRect(5, 6, 12, 15);
        compositor.Composite(frame, output, new RenderOptions(clear, damage: damage));
        for (int y = damage.Y; y < damage.Bottom; y++)
        {
            int offset = (y * size.Width + damage.X) * 4;
            expected.AsSpan(offset, damage.Width * 4).CopyTo(previous.AsSpan(offset));
        }
        Assert.True(previous.AsSpan().SequenceEqual(output.ToRgbaUnpremultiplied()));
    }
}
