using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using AwAUI.Graphics;
using AwAUI.Scene;

namespace AwAUI.Render.Compositing;

/// <summary>软件合成器的可调参数。</summary>
public sealed class CompositorOptions
{
    /// <summary>瓦片边长（设备像素）。默认 256，与 design/18 一致。</summary>
    public int TileSize { get; set; } = 256;

    /// <summary>视口附近额外预渲染的瓦片行数 / 列数（滚动方向会再加一份）。</summary>
    public int PreRenderTiles { get; set; } = 1;

    /// <summary>每帧最多光栅化的瓦片数；用完时缺失的瓦片先用整层内容的低分辨率占位，后续帧再逐步替换为精确瓦片。</summary>
    public int MaxTilesPerFrame { get; set; } = 64;

    /// <summary>是否对「远大于视口」的层内容启用瓦片。默认启用。</summary>
    public bool EnableTiling { get; set; } = true;

    /// <summary>瓦片内容的最小设备像素面积；小于它即使超过视口倍数也不切瓦片。</summary>
    public int TilingThresholdPixels { get; set; } = 512 * 512;

    /// <summary>内容面积超过视口面积的这个倍数才会切瓦片（避免给普通的全屏层切瓦片）。</summary>
    public int TilingViewportFactor { get; set; } = 4;

    /// <summary>单个层组位图允许的最大像素数；超过时整帧回退到压平重放。</summary>
    public long MaxGroupPixels { get; set; } = 1L << 26;
}

/// <summary>一次合成的统计。</summary>
public sealed class CompositorFrameStats
{
    public CompositorFrameStats(
        int layersComposited,
        int layersRasterized,
        int cacheHits,
        int tilesRasterized,
        int tilesMissing,
        bool usedFlattenFallback)
    {
        LayersComposited = layersComposited;
        LayersRasterized = layersRasterized;
        CacheHits = cacheHits;
        TilesRasterized = tilesRasterized;
        TilesMissing = tilesMissing;
        UsedFlattenFallback = usedFlattenFallback;
    }

    /// <summary>参与合成的层数（含没有可见区域的层）。</summary>
    public int LayersComposited { get; }

    /// <summary>本帧重新光栅化的整层内容数（不含瓦片）。</summary>
    public int LayersRasterized { get; }

    /// <summary>本帧直接复用缓存位图 / 瓦片的次数。</summary>
    public int CacheHits { get; }

    public int TilesRasterized { get; }
    public int TilesMissing { get; }

    /// <summary>true 表示当前帧包含软件合成器不支持的能力，已回退为「整帧压平后直接重放」。</summary>
    public bool UsedFlattenFallback { get; }
}

/// <summary>
/// 第一版软件合成器（design/18，不含 UI 集成）：
/// <list type="bullet">
/// <item>把每层的 DisplayList 光栅化到按 <see cref="LayerId"/> 缓存的位图；内容引用相等且边界 / 缩放不变时直接复用。</item>
/// <item>按变换（仅轴对齐缩放 + 平移）、不透明度与滚动偏移把层组合到目标；每层作为一个隔离组，
/// 因此组不透明度、矩形 / 圆角裁剪与混合顺序都与 <see cref="SceneFlattener"/> 对齐。</item>
/// <item>远大于视口的内容层可选切成 256 设备像素的瓦片，只保留视口附近与滚动方向预渲染的瓦片。</item>
/// <item>遇到旋转 / 错切、非 SrcOver 混合、滤镜、背景滤镜或外部表面时，整帧回退到压平重放（结果仍然正确，只是没有层缓存收益）。</item>
/// </list>
/// <para>
/// 坐标与目标：层的根坐标经 <see cref="SceneFrame.Scale"/> 映射到目标设备像素。合成器每次都重画整个目标（损伤部
/// 由 <see cref="SceneDiff"/> 计算，留给将来支持局部合成的后端）；层位置按设备像素四舍五入，所以要和压平结果逐像素一致，
/// 场景应使用整数坐标与整数缩放。
/// </para>
/// <para>
/// 瓦片的已知不完整之处（不要当作已支持）：瓦片只覆盖层自身内容，组位图仍按整层可见范围分配，所以瓦片不降低组位图的峰值内存；
/// 瓦片边界按设备像素对齐，非整数缩放或非像素对齐的层边界下与整层光栅可能有不超过 1 的差异；瓦片之间不做滤镜 / 属性重采样。
/// 图层组本身没有做跨帧缓存。每帧瓦片预算用完时，缺失区域先按整层内容的低分辨率位图做最近邻占位，避免滚动时出现透明洞。
/// </para>
/// <para>本类是单线程状态机：同一个实例只能在同一个线程上使用。</para>
/// </summary>
public sealed class SoftwareCompositor : IDisposable
{
    readonly SoftwareRenderBackend _backend = new();
    readonly CompositorOptions _options;
    readonly Dictionary<LayerId, LayerCache> _cache = new();
    readonly Dictionary<LayerId, Point> _lastScroll = new();
    readonly Dictionary<LayerNode, Rect> _paintRects = new();
    readonly List<Bitmap> _isolatedPool = new();
    const int MaxPooledIsolatedBitmaps = 4;

    long _frameSerial;
    PixelFormat _targetFormat;
    long _viewportPixels;
    int _layersComposited;
    int _layersRasterized;
    int _cacheHits;
    int _tilesRasterized;
    int _tilesMissing;
    int _tilesRemaining;
    bool _usedFallback;
    CompositorFrameStats? _lastStats;

    public SoftwareCompositor(CompositorOptions? options = null) => _options = options ?? new CompositorOptions();

    public CompositorOptions Options => _options;

    /// <summary>缓存中的层数。</summary>
    public int CachedLayerCount => _cache.Count;

    /// <summary>缓存位图（含瓦片）占用的字节数。</summary>
    public long CachedBytes
    {
        get
        {
            long total = 0;
            foreach (var cache in _cache.Values)
            {
                if (cache.Full is not null)
                    total += (long)cache.Full.Bitmap.Width * cache.Full.Bitmap.Height * 4;
                if (cache.Tiles is not null)
                    foreach (var tile in cache.Tiles.Values)
                        total += (long)tile.Target.Bitmap.Width * tile.Target.Bitmap.Height * 4;
                if (cache.Placeholder is not null)
                    total += (long)cache.Placeholder.Bitmap.Width * cache.Placeholder.Bitmap.Height * 4;
            }
            return total;
        }
    }

    /// <summary>
    /// 合成一帧到 <paramref name="target"/>。目标尺寸应与 <see cref="SceneFrame.ViewportSize"/> 一致（不一致时只画到交集）。
    /// </summary>
    public CompositorFrameStats Composite(SceneFrame frame, Bitmap target, Color? clearColor = null) =>
        Composite(frame, target, new RenderOptions(clearColor ?? Color.Transparent));

    /// <summary>
    /// 按 <paramref name="options"/>（清屏色与可选的受损区域裁剪）合成一帧到 <paramref name="target"/>。
    /// 传入 <see cref="RenderOptions.Damage"/> 时只更新受损矩形内的像素，其余区域保留已有内容。
    /// </summary>
    public CompositorFrameStats Composite(SceneFrame frame, Bitmap target, in RenderOptions options)
    {
        if (frame is null) throw new ArgumentNullException(nameof(frame));
        if (target is null) throw new ArgumentNullException(nameof(target));

        ResetFrameCounters();
        if (target.Size.IsEmpty) return CreateStats();

        PixelRect? clip = null;
        if (options.Damage is { } d)
        {
            var bounded = d.Intersect(new PixelRect(0, 0, target.Width, target.Height));
            if (bounded.IsEmpty) return CreateStats();
            clip = bounded;
        }

        _frameSerial++;
        _targetFormat = target.Format;
        _viewportPixels = (long)frame.ViewportSize.Width * frame.ViewportSize.Height;
        _tilesRemaining = Math.Max(0, _options.MaxTilesPerFrame);

        var clear = options.ClearColor;

        if (NeedsFallback(frame.Root, 1.0, frame.Scale))
        {
            _usedFallback = true;
            RenderFlattened(frame, target, clear, clip);
            return CreateStats();
        }

        if (clip is { } c) ClearRect(target, c, clear);
        else target.Clear(clear);

        var root = frame.Root;
        var extent = ComputePaintRect(root, 0);
        var placed = extent.TopLeft.Transform(root.Props.Transform);
        CompositeLayer(root, extent, frame.Scale * root.Props.Transform.M11, target,
            (int)Math.Round(placed.X * frame.Scale), (int)Math.Round(placed.Y * frame.Scale),
            clip, clear.A == 0, 0);

        EvictUnusedLayers();
        return CreateStats();
    }

    /// <summary>丢弃指定层的缓存（内容身份没变但调用方知道像素已失效时使用）。</summary>
    public void Invalidate(LayerId layer)
    {
        if (!_cache.TryGetValue(layer, out var cache)) return;
        DisposeCache(cache);
        _cache.Remove(layer);
        _lastScroll.Remove(layer);
    }

    /// <summary>丢弃全部缓存。</summary>
    public void ClearCache()
    {
        foreach (var cache in _cache.Values) DisposeCache(cache);
        _cache.Clear();
        _lastScroll.Clear();
        _paintRects.Clear();
        for (int i = 0; i < _isolatedPool.Count; i++) _isolatedPool[i].Dispose();
        _isolatedPool.Clear();
    }

    Bitmap RentIsolatedBitmap(int width, int height, PixelFormat format)
    {
        for (int i = _isolatedPool.Count - 1; i >= 0; i--)
        {
            var bmp = _isolatedPool[i];
            if (bmp.Width == width && bmp.Height == height && bmp.Format == format)
            {
                _isolatedPool.RemoveAt(i);
                bmp.Clear(Color.Transparent);
                return bmp;
            }
        }
        return new Bitmap(new PixelSize(width, height), format);
    }

    void ReturnIsolatedBitmap(Bitmap bmp)
    {
        if (_isolatedPool.Count >= MaxPooledIsolatedBitmaps)
        {
            _isolatedPool[0].Dispose();
            _isolatedPool.RemoveAt(0);
        }
        _isolatedPool.Add(bmp);
    }

    public void Dispose()
    {
        ClearCache();
        _backend.Dispose();
    }

    // ---------------------------------------------------------------- 层组

    // 叶子的内容已经光栅化，直接贴到目标，无需再分配透明组位图。
    // 无组透明度且没有蒙版时，目标透明或本层完全覆盖组背景才可直绘，避免改变半透明像素的取整顺序。
    void CompositeLayer(LayerNode node, Rect extent, double deviceScale, Bitmap destination,
        int destX, int destY, PixelRect? clip, bool transparentTarget, int depth)
    {
        if (depth > 512) throw new InvalidOperationException("Layer tree is nested deeper than 512 levels.");
        _layersComposited++;
        if (extent.IsEmpty || !(deviceScale > 0)) return;

        int width = PixelLength(extent.Width * deviceScale);
        int height = PixelLength(extent.Height * deviceScale);
        if (width <= 0 || height <= 0) return;
        if ((long)width * height > _options.MaxGroupPixels)
            throw new InvalidOperationException(
                $"Layer {node.Id} needs a {width}x{height} group bitmap; lower the viewport, enable tiling, or raise MaxGroupPixels.");

        var content = GetOwnContent(node);
        var contentRect = content is { IsEmpty: false } ? GetOwnContentRect(node, content) : Rect.Empty;
        int pixelWidth = Math.Max(1, PixelLength(contentRect.Width * deviceScale));
        int pixelHeight = Math.Max(1, PixelLength(contentRect.Height * deviceScale));
        bool tiled = !contentRect.IsEmpty && ShouldTile(pixelWidth, pixelHeight);
        float opacity = ClampOpacity(node.Props.Opacity);
        bool needsMask = node.Clip is { IsRect: false } || node is EffectLayer { Mask: not null };
        var scroll = node.Props.ScrollOffset;
        var cache = contentRect.IsEmpty ? null : GetOrCreateCache(node.Id, content!, contentRect, deviceScale, tiled);
        int contentX = 0, contentY = 0;
        if (cache is not null && !tiled)
        {
            if (cache.Full is null)
            {
                RasterizeFull(cache, content!, contentRect, deviceScale, pixelWidth, pixelHeight);
                _layersRasterized++;
            }
            else _cacheHits++;

            contentX = (int)Math.Round((float)((contentRect.X - scroll.X - extent.X) * deviceScale));
            contentY = (int)Math.Round((float)((contentRect.Y - scroll.Y - extent.Y) * deviceScale));
        }

        bool coversGroup = cache is { FullIsOpaque: true } && contentX == 0 && contentY == 0
            && pixelWidth == width && pixelHeight == height;
        bool direct = !tiled && !needsMask && (node.Children.Count == 0 || (opacity == 1f && (transparentTarget || coversGroup)));
        int originX = direct ? destX : 0, originY = direct ? destY : 0;
        if (!direct && !tiled && !needsMask && clip is { } dirty)
        {
            // 只隔离损伤区。原点移到子矩形左上角，保留每一层原本的整数像素舍入。
            // 瓦片预取和蒙版采样依赖完整的 extent，不在这里裁减。
            var region = new PixelRect(destX, destY, width, height).Intersect(dirty);
            if (!region.IsEmpty)
            {
                originX = destX - region.X;
                originY = destY - region.Y;
                destX = region.X;
                destY = region.Y;
                width = region.Width;
                height = region.Height;
            }
        }

        Bitmap? isolated = direct ? null : RentIsolatedBitmap(width, height, _targetFormat);
        try
        {
            var group = isolated ?? destination;
            var localClip = direct ? new PixelRect(destX, destY, width, height) : new PixelRect(0, 0, width, height);
            if (direct && clip is { } damage) localClip = localClip.Intersect(damage);

            if (cache is not null)
            {
                if (tiled)
                    DrawTiled(cache, node, content!, group, extent, deviceScale, pixelWidth, pixelHeight, contentRect);
                else
                    Blit(group, cache.Full!.Bitmap, originX + contentX, originY + contentY,
                        direct ? opacity : 1f, localClip, cache.FullIsOpaque);
                _lastScroll[node.Id] = scroll;
            }

            for (int i = 0; i < node.Children.Count; i++)
            {
                var child = node.Children[i];
                var childExtent = ComputePaintRect(child, 0);
                var placed = childExtent.TopLeft.Transform(child.Props.Transform);
                float dx = (float)((placed.X - scroll.X - extent.X) * deviceScale);
                float dy = (float)((placed.Y - scroll.Y - extent.Y) * deviceScale);
                CompositeLayer(child, childExtent, deviceScale * child.Props.Transform.M11, group,
                    originX + (int)Math.Round(dx), originY + (int)Math.Round(dy), localClip, false, depth + 1);
            }

            if (isolated is not null)
            {
                ApplyMasks(node, isolated, extent, deviceScale);
                Blit(destination, isolated, destX, destY, opacity, clip);
            }
        }
        finally
        {
            if (isolated is not null) ReturnIsolatedBitmap(isolated);
        }
    }

    /// <summary>
    /// 本层实际绘制的范围，位于本层局部坐标系（与 <see cref="LayerNode.Bounds"/> 同一坐标系）。
    /// <see cref="LayerNode.Bounds"/> 只是内容范围、不是裁剪：自身内容按 <see cref="DisplayList.Bounds"/> 与 Bounds 的并集计算，
    /// 子层按放置后的范围并入，最后才与 <see cref="LayerNode.Clip"/> 求交。因此超出 Bounds 的内容不会被组位图截断。
    /// </summary>
    Rect ComputePaintRect(LayerNode node, int depth)
    {
        if (depth > 512) throw new InvalidOperationException("Layer tree is nested deeper than 512 levels.");
        if (_paintRects.TryGetValue(node, out var cached)) return cached;

        var scroll = node.Props.ScrollOffset;
        var paint = Rect.Empty;

        var content = GetOwnContent(node);
        if (content is not null && !content.IsEmpty)
        {
            var own = GetOwnContentRect(node, content);
            if (!own.IsEmpty) paint = own.Offset(-scroll.X, -scroll.Y);
        }

        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            var childPaint = ComputePaintRect(child, depth + 1);
            if (childPaint.IsEmpty) continue;
            var placed = childPaint.TransformBounds(child.Props.Transform);
            paint = paint.Union(placed.Offset(-scroll.X, -scroll.Y));
        }

        if (node.Clip is { } clip && !paint.IsEmpty) paint = paint.Intersect(clip.Rect);

        _paintRects[node] = paint;
        return paint;
    }

    /// <summary>自身内容实际覆盖的范围：<see cref="LayerNode.Bounds"/> 与内容包围盒的并集。</summary>
    static Rect GetOwnContentRect(LayerNode node, DisplayList content)
    {
        var contentBounds = content.Bounds;
        if (contentBounds.IsEmpty || !contentBounds.IsFinite) return node.Bounds;
        return node.Bounds.Union(contentBounds);
    }

    static DisplayList? GetOwnContent(LayerNode node) =>
        node switch
        {
            ContentLayer content => content.Content,
            SurfaceLayer surface => surface.Fallback,
            _ => null,
        };

    // ---------------------------------------------------------------- 层内容缓存

    sealed class LayerCache
    {
        public DisplayList Content = DisplayList.Empty;
        public BitmapDependencies? Images;
        public Rect Bounds;
        public double Scale;
        public PixelFormat Format;
        public bool FullIsOpaque;
        public int TileSize; // 0 表示整层；切换瓦片尺寸后不能再沿用旧网格的坐标。
        public BitmapRenderTarget? Full;
        public Dictionary<long, TileRender>? Tiles;
        /// <summary>整层内容的低分辨率近似，只用于填补本帧预算没能光栅化的瓦片。</summary>
        public BitmapRenderTarget? Placeholder;
        public long LastUsedFrame;
    }

    sealed class TileRender
    {
        public TileRender(BitmapRenderTarget target, float originX, float originY, int indexX, int indexY)
        {
            Target = target;
            OriginX = originX;
            OriginY = originY;
            IndexX = indexX;
            IndexY = indexY;
        }

        public BitmapRenderTarget Target { get; }
        public float OriginX { get; }
        public float OriginY { get; }
        public int IndexX { get; }
        public int IndexY { get; }
    }

    static long TileKey(int x, int y) => ((long)x << 32) | (uint)y;

    LayerCache GetOrCreateCache(LayerId id, DisplayList content, Rect contentRect, double scale, bool tiled)
    {
        int tileSize = tiled ? Math.Max(16, _options.TileSize) : 0;
        if (_cache.TryGetValue(id, out var cache))
        {
            if (ReferenceEquals(cache.Content, content) && cache.Bounds == contentRect &&
                cache.Scale == scale && cache.Format == _targetFormat && cache.TileSize == tileSize &&
                (cache.Images is null || cache.Images.IsCurrent()))
            {
                cache.LastUsedFrame = _frameSerial;
                return cache;
            }
            DisposeCache(cache);
        }
        else
        {
            cache = new LayerCache();
            _cache[id] = cache;
        }

        cache.Images = BitmapDependencies.Capture(content);
        cache.Content = content;
        cache.Bounds = contentRect;
        cache.Scale = scale;
        cache.Format = _targetFormat;
        cache.TileSize = tileSize;
        cache.LastUsedFrame = _frameSerial;
        return cache;
    }

    void RasterizeFull(LayerCache cache, DisplayList content, Rect contentRect, double scale, int pixelWidth, int pixelHeight)
    {
        if ((long)pixelWidth * pixelHeight > _options.MaxGroupPixels)
            throw new InvalidOperationException(
                $"Layer content needs a {pixelWidth}x{pixelHeight} bitmap; enable tiling or raise MaxGroupPixels.");

        var size = new PixelSize(pixelWidth, pixelHeight);
        if (cache.Full is null || cache.Full.Bitmap.Size != size)
        {
            cache.Full?.Dispose();
            cache.Full = (BitmapRenderTarget)_backend.CreateOffscreenTarget(size, scale);
        }

        var list = BuildTranslatedList(content, -contentRect.X, -contentRect.Y);
        cache.Full.Render(list, new RenderOptions(Color.Transparent));
        cache.FullIsOpaque = IsOpaque(cache.Full.Bitmap);
    }

    bool ShouldTile(int pixelWidth, int pixelHeight)
    {
        if (!_options.EnableTiling) return false;
        long area = (long)pixelWidth * pixelHeight;
        if (area < _options.TilingThresholdPixels) return false;
        int tileSize = Math.Max(16, _options.TileSize);
        if (pixelWidth <= tileSize * 2 && pixelHeight <= tileSize * 2) return false;
        long viewportThreshold = Math.Max(1L, _viewportPixels) * Math.Max(1, _options.TilingViewportFactor);
        return area > viewportThreshold;
    }

    void DrawTiled(
        LayerCache cache,
        LayerNode node,
        DisplayList content,
        Bitmap group,
        Rect extent,
        double deviceScale,
        int pixelWidth,
        int pixelHeight,
        Rect contentRect)
    {
        cache.Tiles ??= new Dictionary<long, TileRender>();
        int tileSize = cache.TileSize;
        var scroll = node.Props.ScrollOffset;

        var contentVisible = new Rect(extent.X + scroll.X, extent.Y + scroll.Y, extent.Width, extent.Height)
            .Intersect(contentRect);
        if (contentVisible.IsEmpty) return;

        var direction = GetScrollDirection(node.Id, scroll);
        var keep = ExpandForPreRender(contentVisible, contentRect, deviceScale, tileSize, direction);
        EvictTiles(cache, contentRect, deviceScale, keep, tileSize);

        int tileCountX = (int)(((long)pixelWidth + tileSize - 1) / tileSize);
        int tileCountY = (int)(((long)pixelHeight + tileSize - 1) / tileSize);
        int minTx = Math.Max(0, (int)Math.Floor((keep.X - contentRect.X) * deviceScale / tileSize));
        int maxTx = Math.Min(tileCountX - 1, (int)Math.Floor((keep.Right - contentRect.X) * deviceScale / tileSize));
        int minTy = Math.Max(0, (int)Math.Floor((keep.Y - contentRect.Y) * deviceScale / tileSize));
        int maxTy = Math.Min(tileCountY - 1, (int)Math.Floor((keep.Bottom - contentRect.Y) * deviceScale / tileSize));

        for (int ty = minTy; ty <= maxTy; ty++)
        {
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                var tile = GetOrRasterizeTile(cache, content, contentRect, deviceScale, pixelWidth, pixelHeight, tileSize, tx, ty);
                var tileRect = TileLogicalRect(contentRect, deviceScale, tileSize, tx, ty, pixelWidth, pixelHeight);
                if (tile is null)
                {
                    if (tileRect.Intersects(contentVisible))
                    {
                        _tilesMissing++;
                        DrawPlaceholder(cache, content, group, extent, contentRect, contentVisible, tileRect, scroll, deviceScale,
                            pixelWidth, pixelHeight, tileSize);
                    }
                    continue;
                }

                if (!tileRect.Intersects(contentVisible)) continue;

                float dx = (float)((tile.OriginX - scroll.X - extent.X) * deviceScale);
                float dy = (float)((tile.OriginY - scroll.Y - extent.Y) * deviceScale);
                Blit(group, tile.Target.Bitmap, (int)Math.Round(dx), (int)Math.Round(dy), 1f, null);
            }
        }
    }

    TileRender? GetOrRasterizeTile(
        LayerCache cache,
        DisplayList content,
        Rect contentRect,
        double scale,
        int pixelWidth,
        int pixelHeight,
        int tileSize,
        int tx,
        int ty)
    {
        long key = TileKey(tx, ty);
        if (cache.Tiles!.TryGetValue(key, out var existing))
        {
            _cacheHits++;
            return existing;
        }
        if (_tilesRemaining <= 0) return null;

        int tilePixelWidth = Math.Min(tileSize, pixelWidth - tx * tileSize);
        int tilePixelHeight = Math.Min(tileSize, pixelHeight - ty * tileSize);
        if (tilePixelWidth <= 0 || tilePixelHeight <= 0) return null;

        float logicalX = contentRect.X + (float)(tx * tileSize / scale);
        float logicalY = contentRect.Y + (float)(ty * tileSize / scale);
        var target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(
            new PixelSize(tilePixelWidth, tilePixelHeight), scale);
        var list = BuildTranslatedList(content, -logicalX, -logicalY);
        target.Render(list, new RenderOptions(Color.Transparent));

        var tile = new TileRender(target, logicalX, logicalY, tx, ty);
        cache.Tiles[key] = tile;
        _tilesRemaining--;
        _tilesRasterized++;
        return tile;
    }

    /// <summary>低分辨率占位：最长边不超过一个瓦片，且至多为原分辨率的四分之一；只在第一次遇到缺失瓦片时生成。</summary>
    BitmapRenderTarget EnsurePlaceholder(
        LayerCache cache,
        DisplayList content,
        Rect contentRect,
        double scale,
        int pixelWidth,
        int pixelHeight,
        int tileSize)
    {
        if (cache.Placeholder is not null) return cache.Placeholder;

        double ratio = Math.Min(0.25, tileSize / (double)Math.Max(pixelWidth, pixelHeight));
        double placeholderScale = scale * ratio;
        int width = Math.Max(1, PixelLength(contentRect.Width * placeholderScale));
        int height = Math.Max(1, PixelLength(contentRect.Height * placeholderScale));
        var target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(new PixelSize(width, height), placeholderScale);
        target.Render(BuildTranslatedList(content, -contentRect.X, -contentRect.Y), new RenderOptions(Color.Transparent));
        cache.Placeholder = target;
        return target;
    }

    void DrawPlaceholder(
        LayerCache cache,
        DisplayList content,
        Bitmap group,
        Rect extent,
        Rect contentRect,
        Rect contentVisible,
        Rect tileRect,
        Point scroll,
        double scale,
        int pixelWidth,
        int pixelHeight,
        int tileSize)
    {
        var visible = tileRect.Intersect(contentVisible);
        if (visible.IsEmpty) return;
        var placeholder = EnsurePlaceholder(cache, content, contentRect, scale, pixelWidth, pixelHeight, tileSize);

        int x0 = (int)Math.Round((visible.X - scroll.X - extent.X) * scale);
        int y0 = (int)Math.Round((visible.Y - scroll.Y - extent.Y) * scale);
        int x1 = (int)Math.Round((visible.Right - scroll.X - extent.X) * scale);
        int y1 = (int)Math.Round((visible.Bottom - scroll.Y - extent.Y) * scale);
        if (x1 <= x0 || y1 <= y0) return;

        double ps = placeholder.Scale;
        double sourceX = (scroll.X + extent.X + (x0 + 0.5) / scale - contentRect.X) * ps;
        double sourceY = (scroll.Y + extent.Y + (y0 + 0.5) / scale - contentRect.Y) * ps;
        BlitScaledNearest(group, placeholder.Bitmap, x0, y0, x1 - x0, y1 - y0,
            sourceX, sourceY, ps / scale, ps / scale, 1f, null);
    }

    static Rect TileLogicalRect(Rect contentRect, double scale, int tileSize, int tx, int ty, int pixelWidth, int pixelHeight)
    {
        float left = contentRect.X + (float)(tx * tileSize / scale);
        float top = contentRect.Y + (float)(ty * tileSize / scale);
        int pw = Math.Min(tileSize, pixelWidth - tx * tileSize);
        int ph = Math.Min(tileSize, pixelHeight - ty * tileSize);
        return new Rect(left, top, (float)(pw / scale), (float)(ph / scale));
    }

    Rect ExpandForPreRender(Rect contentVisible, Rect contentRect, double scale, int tileSize, Point direction)
    {
        float margin = (float)(Math.Max(0, _options.PreRenderTiles) * tileSize / scale);
        float left = contentVisible.Left - margin;
        float top = contentVisible.Top - margin;
        float right = contentVisible.Right + margin;
        float bottom = contentVisible.Bottom + margin;

        if (direction.X > 0) right += margin;
        else if (direction.X < 0) left -= margin;
        if (direction.Y > 0) bottom += margin;
        else if (direction.Y < 0) top -= margin;

        return Rect.FromLTRB(left, top, right, bottom).Intersect(contentRect);
    }

    Point GetScrollDirection(LayerId id, Point scroll)
    {
        if (!_lastScroll.TryGetValue(id, out var previous)) return Point.Zero;
        return new Point(scroll.X - previous.X, scroll.Y - previous.Y);
    }

    static void EvictTiles(LayerCache cache, Rect contentRect, double scale, Rect keep, int tileSize)
    {
        if (cache.Tiles is null || cache.Tiles.Count == 0) return;

        int minTx = Math.Max(0, (int)Math.Floor((keep.X - contentRect.X) * scale / tileSize));
        int maxTx = (int)Math.Floor((keep.Right - contentRect.X) * scale / tileSize);
        int minTy = Math.Max(0, (int)Math.Floor((keep.Y - contentRect.Y) * scale / tileSize));
        int maxTy = (int)Math.Floor((keep.Bottom - contentRect.Y) * scale / tileSize);

        List<long>? remove = null;
        foreach (var pair in cache.Tiles)
        {
            var tile = pair.Value;
            if (tile.IndexX >= minTx && tile.IndexX <= maxTx && tile.IndexY >= minTy && tile.IndexY <= maxTy)
                continue;
            (remove ??= new List<long>()).Add(pair.Key);
        }

        if (remove is null) return;
        for (int i = 0; i < remove.Count; i++)
        {
            var key = remove[i];
            if (!cache.Tiles.TryGetValue(key, out var tile)) continue;
            tile.Target.Dispose();
            cache.Tiles.Remove(key);
        }
    }

    static DisplayList BuildTranslatedList(DisplayList content, float dx, float dy)
    {
        if (dx == 0 && dy == 0) return content;
        using var context = new DrawingContext();
        context.Translate(dx, dy);
        context.DrawDisplayList(content);
        return context.Finish();
    }

    void DisposeCache(LayerCache cache)
    {
        cache.Full?.Dispose();
        cache.Full = null;
        cache.FullIsOpaque = false;
        cache.Placeholder?.Dispose();
        cache.Placeholder = null;
        if (cache.Tiles is not null)
        {
            foreach (var tile in cache.Tiles.Values) tile.Target.Dispose();
            cache.Tiles.Clear();
            cache.Tiles = null;
        }
    }

    // ---------------------------------------------------------------- 遮罩

    void ApplyMasks(LayerNode node, Bitmap group, Rect extent, double deviceScale)
    {
        if (node.Clip is { IsRect: false } clip) ApplyRoundMask(group, clip, extent, deviceScale);
        if (node is EffectLayer effect && effect.Mask is { } mask) ApplyRoundMask(group, mask, extent, deviceScale);
    }

    void ApplyRoundMask(Bitmap group, RoundRect mask, Rect extent, double scale)
    {
        var rect = new Rect(
            (mask.Rect.X - extent.X) * (float)scale,
            (mask.Rect.Y - extent.Y) * (float)scale,
            mask.Rect.Width * (float)scale,
            mask.Rect.Height * (float)scale);

        if (rect.IsEmpty)
        {
            group.Clear(Color.Transparent);
            return;
        }

        var scaled = new RoundRect(rect,
            ScaleSize(mask.TopLeft, scale), ScaleSize(mask.TopRight, scale),
            ScaleSize(mask.BottomRight, scale), ScaleSize(mask.BottomLeft, scale));

        DisplayList list;
        using (var context = new DrawingContext())
        {
            context.FillRoundRect(scaled, new Paint(Color.White));
            list = context.Finish();
        }

        using var target = (BitmapRenderTarget)_backend.CreateOffscreenTarget(group.Size, 1.0);
        target.Render(list, new RenderOptions(Color.Transparent));
        var alpha = target.Bitmap;

        for (int y = 0; y < group.Height; y++)
        {
            var destination = group.GetRow(y);
            var source = alpha.GetRow(y);
            for (int x = 0; x < group.Width; x++)
            {
                int i = x * 4;
                int a = source[i + 3];
                if (a == 255) continue;
                destination[i] = (byte)((destination[i] * a + 127) / 255);
                destination[i + 1] = (byte)((destination[i + 1] * a + 127) / 255);
                destination[i + 2] = (byte)((destination[i + 2] * a + 127) / 255);
                destination[i + 3] = (byte)((destination[i + 3] * a + 127) / 255);
            }
        }

        group.Invalidate();
    }

    static Size ScaleSize(Size size, double scale) =>
        new((float)(size.Width * scale), (float)(size.Height * scale));

    // ---------------------------------------------------------------- 回退

    bool NeedsFallback(LayerNode node, double accumulatedScale, double frameScale)
    {
        var transform = node.Props.Transform;
        if (!transform.IsScaleTranslate()) return true;

        float scaleX = transform.M11;
        float scaleY = transform.M22;
        if (!IsFinite(scaleX) || !IsFinite(scaleY) || !IsFinite(transform.M31) || !IsFinite(transform.M32))
            return true;
        if (!(scaleX > 0) || scaleX != scaleY) return true;

        double deviceScale = accumulatedScale * scaleX;

        if (node is BackdropLayer) return true;
        if (node is SurfaceLayer surface && surface.Surface is not null) return true;
        if (node is EffectLayer effect && (effect.Filter is not null || effect.BlendMode != BlendMode.SrcOver))
            return true;

        var extent = ComputePaintRect(node, 0);
        if (!extent.IsEmpty)
        {
            double width = Math.Ceiling(extent.Width * frameScale * deviceScale);
            double height = Math.Ceiling(extent.Height * frameScale * deviceScale);
            if (width * height > _options.MaxGroupPixels) return true;
        }

        for (int i = 0; i < node.Children.Count; i++)
            if (NeedsFallback(node.Children[i], deviceScale, frameScale)) return true;

        return false;
    }

    void RenderFlattened(SceneFrame frame, Bitmap target, Color clearColor, PixelRect? clip)
    {
        if (target.Size.IsEmpty) return;

        var list = SceneFlattener.Flatten(frame.Root);
        using var rendered = (BitmapRenderTarget)_backend.CreateOffscreenTarget(target.Size, frame.Scale);
        rendered.Render(list, new RenderOptions(clearColor));
        if (clip is null)
        {
            rendered.Bitmap.CopyTo(target);
            return;
        }

        var area = clip.Value.Intersect(new PixelRect(0, 0, target.Width, target.Height));
        if (area.IsEmpty) return;
        int srcRed = rendered.Bitmap.Format == PixelFormat.Bgra8888 ? 2 : 0;
        int dstRed = target.Format == PixelFormat.Bgra8888 ? 2 : 0;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            var from = rendered.Bitmap.GetRow(y).Slice(area.X * 4, area.Width * 4);
            var to = target.GetRow(y).Slice(area.X * 4, area.Width * 4);
            if (srcRed == dstRed)
            {
                from.CopyTo(to);
            }
            else
            {
                for (int i = 0; i < from.Length; i += 4)
                {
                    to[i + dstRed] = from[i + srcRed];
                    to[i + 1] = from[i + 1];
                    to[i + 2 - dstRed] = from[i + 2 - srcRed];
                    to[i + 3] = from[i + 3];
                }
            }
        }
        target.Invalidate();
    }

    static void ClearRect(Bitmap target, PixelRect rect, Color color)
    {
        var area = rect.Intersect(new PixelRect(0, 0, target.Width, target.Height));
        if (area.IsEmpty) return;
        byte a = ToByte(color.A);
        byte r = ToByte(color.R * color.A);
        byte g = ToByte(color.G * color.A);
        byte b = ToByte(color.B * color.A);
        bool bgra = target.Format == PixelFormat.Bgra8888;
        byte c0 = bgra ? b : r;
        byte c2 = bgra ? r : b;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            var row = target.GetRow(y).Slice(area.X * 4, area.Width * 4);
            for (int i = 0; i < row.Length; i += 4)
            {
                row[i] = c0;
                row[i + 1] = g;
                row[i + 2] = c2;
                row[i + 3] = a;
            }
        }
        target.Invalidate();
    }

    // ---------------------------------------------------------------- 位块合成

    /// <summary>最近邻缩放的预乘 SrcOver（只用于低分辨率瓦片占位；sourceX/Y 是第一个目标像素中心对应的源像素坐标）。</summary>
    static void BlitScaledNearest(
        Bitmap destination,
        Bitmap source,
        int destX,
        int destY,
        int destWidth,
        int destHeight,
        double sourceX,
        double sourceY,
        double stepX,
        double stepY,
        float opacity,
        PixelRect? clip)
    {
        if (opacity <= 0 || destWidth <= 0 || destHeight <= 0 || source.Width <= 0 || source.Height <= 0) return;
        if (opacity > 1) opacity = 1;

        var area = new PixelRect(destX, destY, destWidth, destHeight)
            .Intersect(new PixelRect(0, 0, destination.Width, destination.Height));
        if (clip is { } bounds) area = area.Intersect(bounds);
        if (area.IsEmpty) return;

        int sourceRed = source.Format == PixelFormat.Bgra8888 ? 2 : 0;
        int destinationRed = destination.Format == PixelFormat.Bgra8888 ? 2 : 0;
        int width = area.Width;
        var scaled = new byte[width * 4];

        for (int y = area.Y; y < area.Bottom; y++)
        {
            double fy = sourceY + (y - destY) * stepY;
            int sy = fy <= 0 ? 0 : fy >= source.Height ? source.Height - 1 : (int)Math.Floor(fy);
            var sourceRow = source.GetRow(sy);
            for (int x = 0; x < width; x++)
            {
                double fx = sourceX + (area.X - destX + x) * stepX;
                int sx = fx <= 0 ? 0 : fx >= source.Width ? source.Width - 1 : (int)Math.Floor(fx);
                int si = sx * 4, di = x * 4;
                scaled[di] = sourceRow[si];
                scaled[di + 1] = sourceRow[si + 1];
                scaled[di + 2] = sourceRow[si + 2];
                scaled[di + 3] = sourceRow[si + 3];
            }
            var to = destination.GetRow(y).Slice(area.X * 4, width * 4);
            BlendRow(to, scaled, opacity, sourceRed, destinationRed);
        }

        destination.Invalidate();
    }

    // 仅在整层重新光栅化时检查一次。RGBA / BGRA 的第 4 个字节都是 alpha。
    static bool IsOpaque(Bitmap bitmap)
    {
        var alpha = Vector128.Create(BitConverter.IsLittleEndian ? 0xff000000u : 0xffu);
        for (int y = 0; y < bitmap.Height; y++)
        {
            var row = bitmap.GetRow(y);
            int i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                var blocks = MemoryMarshal.Cast<byte, Vector128<uint>>(row);
                foreach (var block in blocks)
                    if ((block & alpha) != alpha) return false;
                i = blocks.Length * Vector128<byte>.Count;
            }
            for (; i < row.Length; i += 4)
                if (row[i + 3] != 255) return false;
        }
        return true;
    }

    static void Blit(Bitmap destination, Bitmap source, int destX, int destY, float opacity, PixelRect? clip, bool opaque = false)
    {
        if (opacity <= 0 || source.Width <= 0 || source.Height <= 0) return;
        if (opacity > 1) opacity = 1;

        var area = new PixelRect(destX, destY, source.Width, source.Height)
            .Intersect(new PixelRect(0, 0, destination.Width, destination.Height));
        if (clip is { } bounds) area = area.Intersect(bounds);
        if (area.IsEmpty) return;

        // 缓存位图来自软件后端，固定为 Rgba8888；组位图则按目标格式分配。逐字节拷贝必须考虑通道顺序，
        // 否则 Bgra8888 目标（Win32 DIB / X11 帧缓冲）会把红蓝互换。
        int sourceRed = source.Format == PixelFormat.Bgra8888 ? 2 : 0;
        int destinationRed = destination.Format == PixelFormat.Bgra8888 ? 2 : 0;

        int sourceX = area.X - destX;
        int width = area.Width;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            int sourceY = y - destY;
            var from = source.GetRow(sourceY).Slice(sourceX * 4, width * 4);
            var to = destination.GetRow(y).Slice(area.X * 4, width * 4);
            if (opaque && opacity == 1f && sourceRed == destinationRed)
                from.CopyTo(to);
            else
                BlendRow(to, from, opacity, sourceRed, destinationRed);
        }

        destination.Invalidate();
    }

    /// <summary>
    /// 预乘 RGBA 的逐像素 SrcOver，与软件光栅器的 <c>Kernels.SrcOverBitmapRow</c> 使用同一套浮点运算与取整，
    /// 因此按层合成与直接重放逐像素一致。<paramref name="sourceRed"/> / <paramref name="destinationRed"/>
    /// 是红通道在像素中的字节偏移（Bgra8888 为 2），绿通道恒为 1，蓝通道为红通道的对称位置。
    /// </summary>
    static void BlendRow(Span<byte> destination, ReadOnlySpan<byte> source, float opacity, int sourceRed, int destinationRed)
    {
        int sourceBlue = 2 - sourceRed;
        int destinationBlue = 2 - destinationRed;
        const float ToFloat = 1f / 255f;
        for (int i = 0; i < source.Length; i += 4)
        {
            float alpha = source[i + 3] * ToFloat;
            if (opacity >= 1f && alpha >= 1f)
            {
                destination[i + destinationRed] = source[i + sourceRed];
                destination[i + 1] = source[i + 1];
                destination[i + destinationBlue] = source[i + sourceBlue];
                destination[i + 3] = 255;
                continue;
            }

            float coverage = opacity;
            if (coverage <= 0) continue;

            float r = source[i + sourceRed] * ToFloat * coverage;
            float g = source[i + 1] * ToFloat * coverage;
            float b = source[i + sourceBlue] * ToFloat * coverage;
            alpha *= coverage;
            float inverse = 1f - alpha;

            destination[i + destinationRed] = ToByte(r + destination[i + destinationRed] * ToFloat * inverse);
            destination[i + 1] = ToByte(g + destination[i + 1] * ToFloat * inverse);
            destination[i + destinationBlue] = ToByte(b + destination[i + destinationBlue] * ToFloat * inverse);
            destination[i + 3] = ToByte(alpha + destination[i + 3] * ToFloat * inverse);
        }
    }

    static byte ToByte(float value) => (byte)(Math.Max(0f, Math.Min(1f, value)) * 255f + 0.5f);

    static float ClampOpacity(float value)
    {
        if (float.IsNaN(value)) return 1f;
        if (value <= 0f) return 0f;
        return value >= 1f ? 1f : value;
    }

    static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    /// <summary>把逻辑长度 × 缩放换算成设备像素长度，饱和到 int 范围，避免超大输入溢出。</summary>
    static int PixelLength(double value)
    {
        if (!(value > 0)) return 0;
        if (value >= int.MaxValue) return int.MaxValue;
        return (int)Math.Ceiling(value);
    }

    void ResetFrameCounters()
    {
        _layersComposited = 0;
        _layersRasterized = 0;
        _cacheHits = 0;
        _tilesRasterized = 0;
        _tilesMissing = 0;
        _usedFallback = false;
        _paintRects.Clear();
    }

    /// <summary>
    /// 丢弃本帧没有访问到的层的缓存（整层位图、瓦片与滚动记录），避免层离开场景后内存无限增长。
    /// 只在正常合成路径结束后调用；每层在 <see cref="CompositeLayer"/> 中把自己的 <see cref="LayerCache.LastUsedFrame"/>
    /// 更新为当前帧序号，因此按 LastUsedFrame 扫描即可精确淘汰。
    /// </summary>
    void EvictUnusedLayers()
    {
        if (_cache.Count == 0 && _lastScroll.Count == 0) return;

        List<LayerId>? unused = null;
        foreach (var pair in _cache)
            if (pair.Value.LastUsedFrame != _frameSerial)
                (unused ??= new List<LayerId>()).Add(pair.Key);
        if (unused is not null)
            for (int i = 0; i < unused.Count; i++) Invalidate(unused[i]);

        List<LayerId>? staleScroll = null;
        foreach (var id in _lastScroll.Keys)
            if (!_cache.ContainsKey(id))
                (staleScroll ??= new List<LayerId>()).Add(id);
        if (staleScroll is not null)
            for (int i = 0; i < staleScroll.Count; i++) _lastScroll.Remove(staleScroll[i]);
    }

    CompositorFrameStats CreateStats()
    {
        // 统计是不可变快照，稳定帧只保留并复用上一份，不修改调用者已经持有的结果。
        var last = _lastStats;
        if (last is not null && last.LayersComposited == _layersComposited && last.LayersRasterized == _layersRasterized
            && last.CacheHits == _cacheHits && last.TilesRasterized == _tilesRasterized
            && last.TilesMissing == _tilesMissing && last.UsedFlattenFallback == _usedFallback)
            return last;
        return _lastStats = new CompositorFrameStats(_layersComposited, _layersRasterized, _cacheHits, _tilesRasterized, _tilesMissing, _usedFallback);
    }
}
