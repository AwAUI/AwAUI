using System;
using System.Collections.Generic;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Svg;

namespace AwAUI.UI;

/// <summary>
/// 一个元素的 <c>background-image</c> 中 <c>url()</c> 图层与 <c>border-image-source</c> 的 <c>url()</c> 在 <see cref="ImageCache"/> 中的登记
/// （<see cref="Element.BackgroundImages"/>；两者都只影响绘制，共用一份登记）。
/// <list type="bullet">
/// <item>绘制阶段按计算样式对账（<see cref="Update"/>）：新出现的地址登记并开始加载（同步解码时当场可画，异步解码时本帧不画该层），
/// 不再使用的地址释放；样式的图层列表未变时只做一次引用比较。</item>
/// <item>加载完成、动画换帧或 <see cref="ImageCache.NotifyChanged"/> 时只重绘元素（背景图不影响布局）。</item>
/// <item>元素移出树时由 <see cref="ReplacedContent.ReleaseSubtree"/> 释放；重新挂上后下一次绘制重新登记。</item>
/// </list>
/// 同一元素同时作为 <c>img</c> 的内容使用同一来源时，两者是缓存项的不同使用者，各自登记与释放。只能在 UI 线程上使用。
/// </summary>
internal sealed class BackgroundImageSet : IImageUser
{
    readonly Element _owner;
    readonly List<(string Url, ImageEntry Entry)> _entries = new();
    ImageList? _images;
    ImageList? _border;
    ImageList? _mask;
    ImageCache? _cache;

    BackgroundImageSet(Element owner) => _owner = owner;

    /// <summary>当前登记的图片数（测试用）。</summary>
    internal int Count => _entries.Count;

    /// <summary>
    /// 按 <paramref name="images"/> 对账元素的登记：没有 <c>url()</c> 图层且原本没有登记时返回 null（不分配）。
    /// 返回的集合供 <see cref="BoxPainter"/> 按地址查找已解码的内容。
    /// </summary>
    public static BackgroundImageSet? Update(Element owner, ImageList images, ImageCache? cache) => Update(owner, images, ImageList.None, ImageList.None, cache);

    /// <summary>同上，另登记 <c>border-image-source</c>（<paramref name="border"/>）的 <c>url()</c>。</summary>
    public static BackgroundImageSet? Update(Element owner, ImageList images, ImageList border, ImageList mask, ImageCache? cache)
    {
        var set = owner.BackgroundImages;
        if (set is null)
        {
            if (cache is null || (!HasUrl(images) && !HasUrl(border) && !HasUrl(mask))) return null;
            set = owner.BackgroundImages = new BackgroundImageSet(owner);
        }
        set.Reconcile(images, border, mask, cache);
        return set;
    }

    /// <summary>图层列表中是否有 <c>url()</c> 图层。</summary>
    internal static bool HasUrl(ImageList images)
    {
        var layers = images.Layers;
        for (int i = 0; i < layers.Count; i++)
            if (UrlOf(layers[i]) is not null) return true;
        return false;
    }

    void Reconcile(ImageList images, ImageList border, ImageList mask, ImageCache? cache)
    {
        if (ReferenceEquals(images, _images) && ReferenceEquals(border, _border) && ReferenceEquals(mask, _mask) && ReferenceEquals(cache, _cache) && !AnyReleased()) return;
        if (!ReferenceEquals(cache, _cache)) Release();
        _images = images;
        _border = border;
        _mask = mask;
        _cache = cache;
        if (cache is null) return;
        var layers = images.Layers;
        var borderLayers = border.Layers;
        var maskLayers = mask.Layers;
        // 释放不再使用的地址（以及被缓存提前作废的项）
        for (int i = _entries.Count - 1; i >= 0; i--)
        {
            var (url, entry) = _entries[i];
            if (!entry.Released && (Uses(layers, url) || Uses(borderLayers, url) || Uses(maskLayers, url))) continue;
            if (!entry.Released) entry.Cache.Release(entry, this);
            _entries.RemoveAt(i);
        }
        Acquire(layers, cache);
        Acquire(borderLayers, cache);
        Acquire(maskLayers, cache);
    }

    void Acquire(IReadOnlyList<CssImage?> layers, ImageCache cache)
    {
        for (int i = 0; i < layers.Count; i++)
        {
            if (UrlOf(layers[i]) is not { } u || Find(u.Url) is not null) continue;
            ImageSource source;
            try
            {
                source = ImageSource.FromUri(u.Url);
            }
            catch (ArgumentException)
            {
                continue;
            }
            _entries.Add((u.Url, cache.Acquire(source, this)));
        }
    }

    bool AnyReleased()
    {
        foreach (var (_, e) in _entries)
            if (e.Released) return true;
        return false;
    }

    static bool Uses(IReadOnlyList<CssImage?> layers, string url)
    {
        for (int i = 0; i < layers.Count; i++)
            if (UrlOf(layers[i]) is { } u && u.Url == url) return true;
        return false;
    }

    /// <summary>图层引用的 <c>url()</c> 图像：<c>image-set()</c> 取按设备像素比选中的候选。</summary>
    internal static UrlImage? UrlOf(CssImage? layer) => (layer is ImageSet set ? set.Selected : layer) as UrlImage;

    ImageEntry? Find(string url)
    {
        foreach (var (u, e) in _entries)
            if (u == url) return e;
        return null;
    }

    /// <summary>地址对应的已解码内容；加载中、失败或未登记时为 null（该图层不画）。</summary>
    public ImageContent? GetContent(string url) => Find(url) is { Released: false, Content: { } c } ? c : null;

    /// <summary>
    /// 本轮绘制中可见（录制或只遍历都调用）：动画图片据此安排换帧。返回是否含有动画（调用方据此让包含它的单元不做命中表缓存）。
    /// </summary>
    public bool NotePainted()
    {
        bool animated = false;
        foreach (var (_, e) in _entries)
        {
            if (e.Released) continue;
            if (e.Content?.Animation is not null) animated = true;
            e.Cache.NotePainted(e);
        }
        return animated;
    }

    List<(SvgDocument Doc, DisplayList List, float W, float H)>? _svgLists;

    /// <summary>
    /// SVG 图层按图块尺寸录制的 DisplayList（currentColor 为黑色，与作为图片的 SVG 一致）：每个文档只缓存最近一个尺寸，
    /// 尺寸不变的重绘与同一图层的全部图块共用一份录制。
    /// </summary>
    public DisplayList GetSvgList(SvgDocument doc, float width, float height)
    {
        if (!ImageContent.IsSvgEnabled) return DisplayList.Empty;
        _svgLists ??= new();
        for (int i = 0; i < _svgLists.Count; i++)
        {
            var c = _svgLists[i];
            if (!ReferenceEquals(c.Doc, doc)) continue;
            if (c.W == width && c.H == height) return c.List;
            _svgLists.RemoveAt(i);
            break;
        }
        var list = doc.ToDisplayList(new Rect(0, 0, width, height), new SvgRenderOptions { CurrentColor = Color.Black });
        if (_svgLists.Count >= 8) _svgLists.RemoveAt(0);
        _svgLists.Add((doc, list, width, height));
        return list;
    }

    /// <summary>释放全部登记（元素移出树，或换了 <see cref="UIRoot"/>）。</summary>
    public void Release()
    {
        foreach (var (_, e) in _entries)
            if (!e.Released) e.Cache.Release(e, this);
        _entries.Clear();
        _svgLists = null;
        _images = null;
        _border = null;
        _mask = null;
        _cache = null;
    }

    /// <summary>加载完成、换帧或重新加载：背景图不参与布局，只重绘。</summary>
    void IImageUser.OnContentChanged(bool layout) => _owner.MarkDirty(ElementDirtyFlags.Paint);
}
