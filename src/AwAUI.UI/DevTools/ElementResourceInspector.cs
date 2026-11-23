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
/// DisplayList 的资源表（递归展开嵌套列表）得到位图，从 <see cref="TextEngine"/> 得到已注册的字体族，并报告托管堆与
/// DisplayList 命令流的字节数。
/// </summary>
/// <remarks>
/// 能报告的是：位图（尺寸与解码字节数；来源与引用元素不可得）、字体族名（face / 来源 / 已加载表不可得）、
/// 托管堆与 DisplayList 字节数。纹理内存与字形图集在 UI 运行时没有暴露，分别报告 null 与 <see cref="NotSupportedException"/>。
/// 只在 UI 线程上使用。
/// </remarks>
internal sealed class ElementResourceInspector : ResourceInspector
{
    readonly RenderPipeline _pipeline;
    readonly TextEngine _textEngine;
    // 只持弱引用：查询过的位图不会因此被固定在目标生命周期内。
    readonly ImageIdMap _imageIds = new();

    public ElementResourceInspector(RenderPipeline pipeline, TextEngine textEngine)
    {
        _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
        _textEngine = textEngine ?? throw new ArgumentNullException(nameof(textEngine));
    }

    public override IReadOnlyList<ResourceImageInfo> GetImages()
    {
        var images = new List<Bitmap>();
        var seen = new HashSet<Bitmap>();
        Collect(_pipeline.Frame, images, seen);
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

    static void Collect(DisplayList list, List<Bitmap> images, HashSet<Bitmap> seen)
    {
        var resources = list.Resources;
        for (int i = 0; i < resources.Count; i++)
        {
            switch (resources[i])
            {
                case Bitmap bitmap when seen.Add(bitmap):
                    images.Add(bitmap);
                    break;
                case DisplayList child:
                    Collect(child, images, seen);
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

    public override ResourceMemoryInfo GetMemory()
    {
        long displayListBytes = _pipeline.Frame.CommandBytes.Length;
        var breakdown = new Dictionary<string, long> { ["displayList"] = displayListBytes };
        return new ResourceMemoryInfo
        {
            ManagedBytes = GC.GetTotalMemory(false),
            TextureBytes = null,
            DisplayListBytes = displayListBytes,
            Breakdown = breakdown,
        };
    }
}
