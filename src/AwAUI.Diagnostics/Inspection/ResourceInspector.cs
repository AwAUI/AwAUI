using System;
using System.Collections.Generic;
using AwAUI.Diagnostics.Protocol;

namespace AwAUI.Diagnostics.Inspection;

/// <summary>一张已解码的图片（design/20 <c>Resources.getImages</c> 的 <c>Image</c>）。</summary>
public sealed class ResourceImageInfo
{
    public ResourceImageInfo(string id)
    {
        Id = id ?? throw new ArgumentNullException(nameof(id));
    }

    /// <summary>图片标识（同一张位图在同一会话内稳定）。</summary>
    public string Id { get; }
    /// <summary>来源 URL / 路径；不可得时为 null。</summary>
    public string? Source { get; set; }
    /// <summary>像素尺寸。</summary>
    public Size Size { get; set; }
    /// <summary>解码后的字节数（RGBA 8 位每通道）。</summary>
    public long DecodedBytes { get; set; }
    /// <summary>引用该图片的元素 id；不可得时为空数组。</summary>
    public IReadOnlyList<long> UsedBy { get; set; } = Array.Empty<long>();
}

/// <summary>一种已加载的字体（design/20 <c>Resources.getFonts</c> 的 <c>Font</c>）。</summary>
public sealed class ResourceFontInfo
{
    public ResourceFontInfo(string family)
    {
        Family = family ?? throw new ArgumentNullException(nameof(family));
    }

    /// <summary>字体族名。</summary>
    public string Family { get; }
    /// <summary>具体字型（face）名；不可得时为 null。</summary>
    public string? Face { get; set; }
    /// <summary>来源（文件路径 / 系统）；不可得时为 null。</summary>
    public string? Source { get; set; }
    /// <summary>已加载的表（<c>cmap</c>、<c>glyf</c> 等）；不可得时为空数组。</summary>
    public IReadOnlyList<string> LoadedTables { get; set; } = Array.Empty<string>();
}

/// <summary>图集页（design/20 <c>Resources.getAtlas</c>）。</summary>
public sealed class ResourceAtlasInfo
{
    public ResourceAtlasInfo(ReadOnlyMemory<byte> png, double usage)
    {
        Png = png;
        Usage = usage;
    }

    /// <summary>该页的 PNG 编码图像。</summary>
    public ReadOnlyMemory<byte> Png { get; }
    /// <summary>该页的占用率（0–1）。</summary>
    public double Usage { get; }
}

/// <summary>
/// 内存统计（design/20 <c>Resources.getMemory</c>）。无法从当前运行时得到的字段为 null（协议层写成 JSON null），不猜测。
/// </summary>
public sealed class ResourceMemoryInfo
{
    /// <summary>托管堆字节数（<c>GC.GetTotalMemory(false)</c>）。</summary>
    public long ManagedBytes { get; set; }
    /// <summary>纹理内存（字节）；后端不报告时为 null。</summary>
    public long? TextureBytes { get; set; }
    /// <summary>最近一帧 DisplayList 命令流的字节数（顶层列表）。</summary>
    public long DisplayListBytes { get; set; }
    /// <summary>按类别的细分（至少含 <c>displayList</c>）；不可得的类别不出现。</summary>
    public IReadOnlyDictionary<string, long> Breakdown { get; set; } = new Dictionary<string, long>();
}

/// <summary>
/// 资源检查接缝：<c>Resources</c> 域（design/20 <c>Resources</c>）的数据源。UI 层基于 <c>RenderPipeline</c> 的
/// DisplayList 资源表与 <c>TextEngine</c> 实现派生类，赋给 <see cref="Protocol.DevToolsTarget.Resources"/>。
/// </summary>
/// <remarks>
/// <para>线程与错误约定同 <see cref="InspectableTree"/>：只在目标的 UI 线程上调用；不支持的操作抛 <see cref="NotSupportedException"/>
/// （-32004），例如 <see cref="GetAtlas"/> 在运行时没有暴露字形图集时。</para>
/// <para>当前实现能报告：DisplayList 资源表中的位图（尺寸与解码字节数，来源与引用元素不可得）、
/// 文本引擎已注册的字体族名（face / 来源 / 已加载表不可得）、托管堆与 DisplayList 字节数。纹理内存与字形图集不可得。</para>
/// </remarks>
public abstract class ResourceInspector
{
    internal DevToolsTarget? Owner;

    /// <summary>所属目标（赋给 <see cref="Protocol.DevToolsTarget.Resources"/> 后设置）。</summary>
    public DevToolsTarget? Target => Owner;

    /// <summary>已解码的图片；没有时为空的列表。</summary>
    public abstract IReadOnlyList<ResourceImageInfo> GetImages();

    /// <summary>已加载的字体；没有时为空的列表。</summary>
    public abstract IReadOnlyList<ResourceFontInfo> GetFonts();

    /// <summary>
    /// 图集页的图像与占用率。<paramref name="kind"/> 为 <c>glyph</c> / <c>color</c> / <c>mask</c>，<paramref name="page"/> 为页索引。
    /// 运行时没有暴露对应图集时抛 <see cref="NotSupportedException"/>。
    /// </summary>
    public abstract ResourceAtlasInfo GetAtlas(string kind, int page);

    /// <summary>内存统计。</summary>
    public abstract ResourceMemoryInfo GetMemory();
}
