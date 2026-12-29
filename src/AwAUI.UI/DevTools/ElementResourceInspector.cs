using System;
using System.Collections.Generic;
using AwAUI.Diagnostics;
using AwAUI.Diagnostics.Inspection;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 图片 → 会话内稳定 id 的映射。只持弱引用：查询图片不会让位图（及其非托管像素缓冲）活到目标释放。
/// </summary>
internal sealed class ImageIdMap
{
    readonly ObjectRegistry _ids = new();

    /// <summary>位图的 id（首次出现时分配，之后稳定）。</summary>
    public string GetId(Bitmap bitmap) =>
        "img" + _ids.GetOrAddId(bitmap).ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// DevTools <c>Resources</c> 域的数据源（design/20 <c>Resources</c>）：扫描 <see cref="RenderPipeline"/> 最近一帧
/// DisplayList 的资源表（递归展开嵌套列表）得到位图，从 <see cref="TextEngine"/> 得到已注册的字体族，
/// 遍历 <see cref="UIRoot"/> 元素/组件树统计存活对象，并报告托管堆、进程 WorkingSet、GC 分代、分配速率与
/// DisplayList 命令流的字节数。
/// </summary>
/// <remarks>
/// 能报告的是：位图（尺寸与解码字节数；来源与引用元素不可得）、字体族名（face / 来源 / 已加载表不可得）、
/// 托管堆、进程 WorkingSet、GC 分代与分配速率、存活 Element / Component / Bitmap / 空闲缓存图片统计与 DisplayList 字节数。
/// 纹理内存与字形图集在 UI 运行时没有暴露，分别报告 null 与 <see cref="NotSupportedException"/>。
/// 只在 UI 线程上使用。
/// </remarks>
internal sealed class ElementResourceInspector : ResourceInspector
{
    readonly UIRoot? _root;
    readonly RenderPipeline _pipeline;
    readonly TextEngine _textEngine;
    readonly RenderBackend? _backend;
    readonly ProcessMemorySampler _memorySampler = new();
    // 只持弱引用：查询过的位图不会因此被固定在目标生命周期内。
    readonly ImageIdMap _imageIds = new();

    public ElementResourceInspector(RenderPipeline pipeline, TextEngine textEngine)
        : this(null, pipeline, textEngine, null)
    {
    }

    public ElementResourceInspector(UIRoot? root, RenderPipeline pipeline, TextEngine textEngine, RenderBackend? backend = null)
    {
        _root = root;
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
        _backend = backend;
    }

    public override IReadOnlyList<ResourceImageInfo> GetImages()
    {
        var images = new List<Bitmap>();
        var seen = new HashSet<Bitmap>();
        var seenLists = new HashSet<DisplayList>();
        Collect(_pipeline.Frame, images, seen, seenLists);
        var result = new List<ResourceImageInfo>(images.Count);
        foreach (var bitmap in images)
        {
            result.Add(new ResourceImageInfo(_imageIds.GetId(bitmap))
            {
                Size = new Size(bitmap.Width, bitmap.Height),
                DecodedBytes = (long)bitmap.Width * bitmap.Height * 4,
            });
        }
        return result;
    }

    static void Collect(DisplayList list, List<Bitmap>? images, HashSet<Bitmap> seen, HashSet<DisplayList> seenLists)
    {
        if (!seenLists.Add(list)) return;
        var resources = list.Resources;
        for (int i = 0; i < resources.Count; i++)
        {
            switch (resources[i])
            {
                case Bitmap bitmap when seen.Add(bitmap):
                    images?.Add(bitmap);
                    break;
                case DisplayList child:
                    Collect(child, images, seen, seenLists);
                    break;
            }
        }
    }

    public override IReadOnlyList<ResourceFontInfo> GetFonts()
    {
        var names = _textEngine.Fonts.FamilyNames;
        var result = new List<ResourceFontInfo>(names.Count);
        foreach (var name in names) result.Add(new ResourceFontInfo(name));
        return result;
    }

    public override ResourceAtlasInfo GetAtlas(string kind, int page) =>
        throw new NotSupportedException("Glyph atlas pages are not exposed by the UI runtime.");

    public override ResourceMemoryInfo GetMemory() => GetMemoryCore(null, null);

    ResourceMemoryInfo GetMemoryCore(Dictionary<string, int>? tagCounts, Dictionary<string, int>? componentTypeCounts)
    {
        var seenBitmaps = new HashSet<Bitmap>();
        var seenLists = new HashSet<DisplayList>();
        Collect(_pipeline.Frame, null, seenBitmaps, seenLists);
        long bitmapDecodedBytes = 0;
        foreach (var bmp in seenBitmaps)
            bitmapDecodedBytes += (long)bmp.Width * bmp.Height * 4;

        long displayListBytes = _pipeline.Frame.CommandBytes.Length;
        var breakdown = new Dictionary<string, long>(StringComparer.Ordinal) { ["displayList"] = displayListBytes };
        if (bitmapDecodedBytes > 0) breakdown["bitmaps"] = bitmapDecodedBytes;

        int? elementCount = null;
        int? componentCount = null;
        int? retainedCount = null;
        long? retainedBytes = null;
        if (_root is not null)
        {
            CountLiveTree(_root.RootElement, out int elements, out int components, tagCounts, componentTypeCounts);
            elementCount = elements;
            componentCount = components;
            var cache = _root.ImagesOrNull;
            retainedCount = cache?.RetainedCount ?? 0;
            retainedBytes = cache?.RetainedDecodedBytes ?? 0;
            if (retainedBytes > 0) breakdown["retainedImages"] = retainedBytes.Value;
        }

        long? textureBytes = null;
        if (_backend?.GetCacheMetrics() is { } cacheMetrics)
        {
            textureBytes = cacheMetrics.TotalTextureBytes;
            breakdown["renderImageCache"] = cacheMetrics.ImageCacheBytes;
            breakdown["renderImageCacheBudget"] = cacheMetrics.ImageCacheBudgetBytes;
            if (cacheMetrics.RetainedLayerBudgetBytes > 0)
            {
                breakdown["gpuLayerCache"] = cacheMetrics.RetainedLayerBytes;
                breakdown["gpuLayerCacheBudget"] = cacheMetrics.RetainedLayerBudgetBytes;
            }
            breakdown["glyphCache"] = cacheMetrics.GlyphCacheBytes;
            breakdown["glyphCacheBudget"] = cacheMetrics.GlyphCacheBudgetBytes;
        }

        var info = new ResourceMemoryInfo
        {
            ManagedBytes = GC.GetTotalMemory(false),
            TextureBytes = textureBytes,
            DisplayListBytes = displayListBytes,
            ElementCount = elementCount,
            ComponentCount = componentCount,
            BitmapCount = seenBitmaps.Count,
            BitmapDecodedBytes = bitmapDecodedBytes,
            RetainedImageCount = retainedCount,
            RetainedImageBytes = retainedBytes,
            Breakdown = breakdown,
        };
        _memorySampler.Populate(info);
        return info;
    }

    public override MemorySnapshot TakeMemorySnapshot(long id, string? label = null)
    {
        var tagCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var compCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var memory = GetMemoryCore(tagCounts, compCounts);

        return new MemorySnapshot(id, label ?? string.Empty)
        {
            Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ManagedBytes = memory.ManagedBytes,
            WorkingSetBytes = memory.WorkingSetBytes,
            DisplayListBytes = memory.DisplayListBytes,
            TextureBytes = memory.TextureBytes,
            Gen0Collections = memory.Gen0Collections,
            Gen1Collections = memory.Gen1Collections,
            Gen2Collections = memory.Gen2Collections,
            AllocatedBytes = memory.AllocatedBytes,
            AllocationRateBytesPerSec = memory.AllocationRateBytesPerSec,
            ElementCount = memory.ElementCount ?? 0,
            ComponentCount = memory.ComponentCount ?? 0,
            BitmapCount = memory.BitmapCount ?? 0,
            BitmapDecodedBytes = memory.BitmapDecodedBytes ?? 0,
            RetainedImageCount = memory.RetainedImageCount ?? 0,
            RetainedImageBytes = memory.RetainedImageBytes ?? 0,
            ElementTagCounts = tagCounts,
            ComponentTypeCounts = compCounts,
        };
    }

    /// <summary>迭代遍历元素树（避免极深树栈溢出）统计存活 Element 与 Component 及其类型分布；跳过 DevTools 自身停靠面板子树。</summary>
    static void CountLiveTree(
        Element root,
        out int elementCount,
        out int componentCount,
        Dictionary<string, int>? tagCounts,
        Dictionary<string, int>? componentTypeCounts)
    {
        elementCount = 0;
        var seenComponents = new HashSet<Component>();
        var stack = new Stack<Element>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            if (UIDevTools.IsInternalSelf(e)) continue;
            elementCount++;
            if (tagCounts is not null)
            {
                string tag = e.IsTextNode ? "#text" : (e.Tag ?? "?");
                tagCounts.TryGetValue(tag, out int c);
                tagCounts[tag] = c + 1;
            }
            for (var owner = e.Owner; owner is not null; owner = owner.ParentComponent)
            {
                if (!seenComponents.Add(owner)) break;
                if (componentTypeCounts is not null)
                {
                    string name = owner.GetType().Name;
                    componentTypeCounts.TryGetValue(name, out int c);
                    componentTypeCounts[name] = c + 1;
                }
            }
            var children = e.Children;
            for (int i = children.Count - 1; i >= 0; i--) stack.Push(children[i]);
        }
        componentCount = seenComponents.Count;
    }
}
