using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Raster;

namespace AwAUI.RenderTests;

/// <summary>
/// 盒阴影蒙版缓存（design/01「内存规则」）：相同几何的阴影复用上次的结果，裁剪后的子区域也能命中，
/// 且命中的结果与重新计算逐位相同；缓存总量有上限。
/// </summary>
public class ShadowCacheTests
{
    static readonly PixelRect Window = new(0, 0, 400, 300);

    static BoxShadowCmd Shadow(float blur = 30, bool inset = false) => new()
    {
        Shape = new RoundRect(new Rect(80, 60, 200, 120), 16),
        OffsetX = 0, OffsetY = 10, Blur = blur, Spread = 0,
        Color = Color.Parse("#1e293b"),
        Inset = inset ? 1 : 0,
    };

    static ShadowRasterizer Create() => new(new Rasterizer());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Same_shadow_reuses_the_cached_mask(bool inset)
    {
        var shadows = Create();
        var cmd = Shadow(inset: inset);
        Assert.True(shadows.Compute(cmd, Matrix3x2.Identity, Window, Window, out var first, out var rect1, out var out1));
        Assert.True(shadows.Compute(cmd, Matrix3x2.Identity, Window, Window, out var second, out var rect2, out var out2));
        Assert.Same(first, second);
        Assert.Equal(rect1, rect2);
        Assert.Equal(out1, out2);
        Assert.Equal(1, shadows.CacheHits);
    }

    static BoxShadowCmd At(BoxShadowCmd c, float x, float y)
    {
        c.Shape = new RoundRect(new Rect(x, y, c.Shape.Rect.Width, c.Shape.Rect.Height), 16);
        return c;
    }

    [Theory]
    [InlineData(false, 1f)]
    [InlineData(true, 1f)]
    [InlineData(false, 2f)]
    [InlineData(false, 0.5f)]
    public void Shadows_of_the_same_shape_at_different_positions_share_one_mask(bool inset, float scale)
    {
        var ctm = Matrix3x2.CreateScale(scale);
        var window = new PixelRect(0, 0, (int)(400 * scale), (int)(600 * scale));
        var a = At(Shadow(inset: inset), 100, 100);
        var b = At(Shadow(inset: inset), 100, 340);   // 同一列表中下方的卡片
        var shared = Create();
        Assert.True(shared.Compute(a, ctm, window, window, out var ma, out var ra, out _));
        Assert.True(shared.Compute(b, ctm, window, window, out var mb, out var rb, out var ob));
        Assert.Same(ma, mb);
        Assert.Equal(1, shared.CacheHits);
        Assert.Equal(rb.Width, ra.Width);

        // 与单独计算（新的光栅器、没有缓存）逐位相同：结果不取决于渲染顺序
        Assert.True(Create().Compute(b, ctm, window, window, out var fresh, out var freshRect, out var freshOut));
        Assert.Equal(freshOut, ob);
        for (int y = ob.Y; y < ob.Bottom; y++)
        for (int x = ob.X; x < ob.Right; x++)
            Assert.Equal(fresh[(y - freshRect.Y) * freshRect.Width + (x - freshRect.X)], mb[(y - rb.Y) * rb.Width + (x - rb.X)]);
    }

    [Fact]
    public void Large_blur_with_downsampling_is_shared_across_positions()
    {
        var window = new PixelRect(0, 0, 1200, 1600);
        var a = At(Shadow(blur: 120), 300, 300);
        var b = At(Shadow(blur: 120), 300, 900);
        var shared = Create();
        Assert.True(shared.Compute(a, Matrix3x2.Identity, window, window, out var ma, out _, out _));
        Assert.True(shared.Compute(b, Matrix3x2.Identity, window, window, out var mb, out var rb, out var ob));
        Assert.Same(ma, mb);
        Assert.True(Create().Compute(b, Matrix3x2.Identity, window, window, out var fresh, out var freshRect, out _));
        for (int y = ob.Y; y < ob.Bottom; y++)
        for (int x = ob.X; x < ob.Right; x++)
            Assert.Equal(fresh[(y - freshRect.Y) * freshRect.Width + (x - freshRect.X)], mb[(y - rb.Y) * rb.Width + (x - rb.X)]);
    }

    [Fact]
    public void Shadows_crossing_the_window_edge_reuse_canonical_mask_when_within_budget()
    {
        var shared = Create();
        var inside = At(Shadow(), 80, 60);
        var edge = At(Shadow(), 300, 60);   // 阴影范围越过窗口右缘（窗口宽 400），但仍在常规像素预算内
        Assert.True(shared.Compute(inside, Matrix3x2.Identity, Window, Window, out var mi, out _, out _));
        Assert.True(shared.Compute(edge, Matrix3x2.Identity, Window, Window, out var me, out var re, out var oe));
        Assert.Same(mi, me);
        Assert.Equal(1, shared.CacheHits);
        Assert.True(oe.X >= Window.X && oe.Y >= Window.Y && oe.Right <= Window.Right && oe.Bottom <= Window.Bottom);

        // 与单独计算（新的光栅器、没有缓存）逐位相同：结果不取决于渲染顺序
        Assert.True(Create().Compute(edge, Matrix3x2.Identity, Window, Window, out var fresh, out var freshRect, out var freshOut));
        Assert.Equal(freshOut, oe);
        for (int y = oe.Y; y < oe.Bottom; y++)
        for (int x = oe.X; x < oe.Right; x++)
        {
            float a = me[(y - re.Y) * re.Width + (x - re.X)];
            float b = fresh[(y - freshRect.Y) * freshRect.Width + (x - freshRect.X)];
            Assert.Equal(b, a);
        }

        // 超出工作区像素预算且越过窗口边界的阴影回退到原位置计算，不跨位置共享规范缓存
        var oversized = new BoxShadowCmd
        {
            Shape = new RoundRect(new Rect(300, 60, 2200, 2200), 16),
            OffsetX = 0, OffsetY = 10, Blur = 30, Spread = 0,
            Color = Color.Parse("#1e293b"),
        };
        var oversizedEdge = new BoxShadowCmd
        {
            Shape = new RoundRect(new Rect(340, 60, 2200, 2200), 16),
            OffsetX = 0, OffsetY = 10, Blur = 30, Spread = 0,
            Color = Color.Parse("#1e293b"),
        };
        var fallback = Create();
        Assert.True(fallback.Compute(oversized, Matrix3x2.Identity, Window, Window, out var mo1, out _, out _));
        Assert.True(fallback.Compute(oversizedEdge, Matrix3x2.Identity, Window, Window, out var mo2, out _, out _));
        Assert.NotSame(mo1, mo2);
        Assert.Equal(0, fallback.CacheHits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clipped_request_hits_and_matches_a_fresh_computation(bool inset)
    {
        var cmd = Shadow(inset: inset);
        var clip = new PixelRect(60, 40, 90, 70);   // 局部重画：只要阴影的左上角

        var cached = Create();
        Assert.True(cached.Compute(cmd, Matrix3x2.Identity, Window, Window, out _, out _, out _));
        Assert.True(cached.Compute(cmd, Matrix3x2.Identity, clip, Window, out var hit, out var hitRect, out var hitOut));
        Assert.Equal(1, cached.CacheHits);

        Assert.True(Create().Compute(cmd, Matrix3x2.Identity, clip, Window, out var fresh, out var freshRect, out var freshOut));
        Assert.Equal(freshOut, hitOut);
        for (int y = hitOut.Y; y < hitOut.Bottom; y++)
        for (int x = hitOut.X; x < hitOut.Right; x++)
        {
            float a = hit[(y - hitRect.Y) * hitRect.Width + (x - hitRect.X)];
            float b = fresh[(y - freshRect.Y) * freshRect.Width + (x - freshRect.X)];
            Assert.True(a == b, $"({x},{y}): cached {a} vs fresh {b}");
        }
    }

    [Fact]
    public void Partial_request_caches_the_whole_shadow_and_different_geometry_misses()
    {
        var shadows = Create();
        var clip = new PixelRect(60, 40, 90, 70);
        Assert.True(shadows.Compute(Shadow(), Matrix3x2.Identity, clip, Window, out var small, out _, out _));
        // 阴影完整位于窗口内：即使只请求一个角，规范计算也一次算出整个阴影，随后的完整请求直接命中
        Assert.True(shadows.Compute(Shadow(), Matrix3x2.Identity, Window, Window, out var full, out _, out _));
        Assert.Same(small, full);
        Assert.Equal(1, shadows.CacheHits);
        Assert.Equal(full.Length, shadows.CachedFloats);

        Assert.True(shadows.Compute(Shadow(blur: 12), Matrix3x2.Identity, Window, Window, out var other, out _, out _));
        Assert.NotSame(full, other);
        Assert.True(shadows.Compute(Shadow(), Matrix3x2.CreateScale(2), Window, Window, out var scaled, out _, out _));
        Assert.NotSame(full, scaled);
        Assert.Equal(1, shadows.CacheHits);
    }

    [Fact]
    public void Cache_stays_within_its_budget()
    {
        var shadows = Create();
        for (int i = 0; i < 40; i++)
        {
            Assert.True(shadows.Compute(Shadow(blur: 10 + i), Matrix3x2.Identity, Window, Window, out _, out _, out _));
            Assert.InRange(shadows.CachedFloats, 0, ShadowRasterizer.MaxCachedFloats);
        }
    }

    [Fact]
    public void Transparent_box_shadows_are_skipped_without_polluting_cache()
    {
        var dc = new DrawingContext();
        var shape = new RoundRect(new Rect(30, 30, 160, 100), 12);
        dc.DrawBoxShadow(shape, new BoxShadow(0, 0, 0, 0, Color.Transparent));
        dc.DrawBoxShadow(shape, new BoxShadow(0, 6, 12, 0, new Color(0, 0, 0, 0)));
        dc.DrawBoxShadow(shape, new BoxShadow(0, 4, 8, 0, new Color(0, 0, 0, 0), inset: true));
        var dl = dc.Finish();
        using var backend = new AwAUI.Render.SoftwareRenderBackend { RasterThreads = 1 };
        using var target = (AwAUI.Render.BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(240, 180), 1.0);
        target.Render(dl, new RenderOptions(Color.White));
        Assert.Equal(0, target.LastFrameStats.RasterizedPixels);
        Assert.Equal(Color.White, target.Bitmap.GetPixel(30, 30));
    }

    [Theory]
    [InlineData(1f, 3f, 0f, 1f, 0f)]
    [InlineData(2f, 3f, 0f, 1f, 0f)]
    [InlineData(2f, 15f, 0f, 10f, -3f)]
    [InlineData(1.5f, 6f, 2f, 4f, 2f)]
    public void Nine_slice_outer_shadow_matches_full_raster_and_shares_cache_across_sizes(float scale, float blur, float ox, float oy, float spread)
    {
        var dc = new DrawingContext();
        dc.DrawBoxShadow(new RoundRect(new Rect(30, 30, 420, 180), 12), new BoxShadow(ox, oy, blur, spread, Color.Parse("#00000040")));
        var dl = dc.Finish();
        int pw = (int)(500 * scale), ph = (int)(260 * scale);
        Bitmap nine, full;
        using (var sw = new AwAUI.Render.SoftwareRenderBackend { RasterThreads = 1 })
        using (var t = (AwAUI.Render.BitmapRenderTarget)sw.CreateOffscreenTarget(new PixelSize(pw, ph), scale))
        {
            t.Render(dl, new RenderOptions(Color.White));
            nine = new Bitmap(t.Bitmap.Size);
            t.Bitmap.CopyTo(nine);
        }
        try
        {
            // WorkPixelsOverride 非空时走原始完整路径，验证九宫格输出与完整光栅误差在 1/255 以内
            ShadowRasterizer.WorkPixelsOverride = long.MaxValue;
            using var sw = new AwAUI.Render.SoftwareRenderBackend { RasterThreads = 1 };
            using var t = (AwAUI.Render.BitmapRenderTarget)sw.CreateOffscreenTarget(new PixelSize(pw, ph), scale);
            t.Render(dl, new RenderOptions(Color.White));
            full = new Bitmap(t.Bitmap.Size);
            t.Bitmap.CopyTo(full);
        }
        finally
        {
            ShadowRasterizer.WorkPixelsOverride = null;
        }
        using (nine)
        using (full)
        {
            int worst = 0;
            for (int y = 0; y < ph; y++)
            for (int x = 0; x < pw; x++)
            {
                var a = nine.GetPixel(x, y);
                var b = full.GetPixel(x, y);
                worst = Math.Max(worst, (int)Math.Round(Math.Max(Math.Max(Math.Abs(a.R - b.R), Math.Abs(a.G - b.G)), Math.Abs(a.B - b.B)) * 255));
            }
            Assert.True(worst <= 1, $"scale={scale} blur={blur}: max channel diff {worst}");
        }

        // 不同尺寸的卡片共享同一份九宫格阴影缓存（包含 scale=1.5 非整数缩放与 k>1 降采样模糊）
        var sr = Create();
        var win = new PixelRect(0, 0, (int)(1200 * scale), (int)(800 * scale));
        var ctm = Matrix3x2.CreateScale(scale);
        var cardA = new BoxShadowCmd { Shape = new RoundRect(new Rect(40, 40, 600, 300), 12), OffsetX = ox, OffsetY = oy, Blur = blur, Spread = spread, Color = Color.Parse("#000000ff"), Inset = 0 };
        var cardB = new BoxShadowCmd { Shape = new RoundRect(new Rect(40, 40, 820, 420), 12), OffsetX = ox, OffsetY = oy, Blur = blur, Spread = spread, Color = Color.Parse("#000000ff"), Inset = 0 };
        Assert.True(sr.ComputePatch(cardA, ctm, win, win, out var pA));
        Assert.True(pA.IsNineSlice);
        Assert.True(sr.ComputePatch(cardB, ctm, win, win, out var pB));
        Assert.True(pB.IsNineSlice);
        Assert.Same(pA.Mask, pB.Mask);
        Assert.Equal(1, sr.CacheHits);
    }

    [Fact]
    public void Large_card_outer_shadow_above_work_limit_still_folds_into_nine_slice_atlas_patch()
    {
        // A 1380x937 card at 2x Retina has device area 2760x1874 = 5.17M pixels (> MaxShadowWorkPixels 4M),
        // yet nine-slice folding reduces it to a tiny canonical patch that fits in the GPU atlas.
        var sr = Create();
        var win = new PixelRect(0, 0, 2760, 4400);
        var ctm = Matrix3x2.CreateScale(2f);
        var largeCard = new BoxShadowCmd
        {
            Shape = new RoundRect(new Rect(0, 0, 1380, 937.5f), 12),
            OffsetX = 0,
            OffsetY = 2,
            Blur = 8,
            Spread = 0,
            Color = Color.Parse("#00000033"),
            Inset = 0,
        };

        Assert.True(sr.TryComputeAtlasPatch(largeCard, ctm, win, win, maxMaskDim: 960, maxMaskPixels: 360_000, out var patch, out bool invisible));
        Assert.False(invisible);
        Assert.True(patch.IsNineSlice);
        Assert.InRange(patch.MaskRect.Width, 1, 960);
        Assert.InRange(patch.MaskRect.Height, 1, 960);
        Assert.True((long)patch.MaskRect.Width * patch.MaskRect.Height <= 360_000);

        // Second frame hits cache with near-zero allocation
        long before = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(sr.TryComputeAtlasPatch(largeCard, ctm, win, win, maxMaskDim: 960, maxMaskPixels: 360_000, out var hit, out _));
        long alloc = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Same(patch.Mask, hit.Mask);
        Assert.True(alloc < 64 * 1024, $"Expected < 64 KB on cached large-card shadow hit, got {alloc:N0} B.");
    }
}
