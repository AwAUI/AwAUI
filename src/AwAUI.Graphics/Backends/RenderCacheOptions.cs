using System;

namespace AwAUI.Graphics;

/// <summary>
/// 渲染后端资源缓存预算配置（适用于低显存工业工控机、集成显卡或需要严格控制常驻显存/内存的桌面与嵌入式场景）。
/// 未显式设置的字段保持各后端默认值。
/// </summary>
public sealed class RenderCacheOptions
{
    /// <summary>
    /// GPU 离屏资源总预算（字节，类似 Avalonia 的 <c>SkiaOptions.MaxGpuResourceSizeBytes</c>）。
    /// 当 <see cref="MaxGpuImageCacheBytes"/> 或 <see cref="MaxGpuLayerCacheBytes"/> 未单独指定时，
    /// 按 60%（图片纹理缓存）/ 40%（离屏保留层缓存）分配预算；设为 null 或 ≤ 0 使用默认预算。
    /// </summary>
    public long? MaxGpuResourceBytes { get; set; }

    /// <summary>GPU 图片纹理 LRU 缓存字节上限（默认 48 MiB）。</summary>
    public long? MaxGpuImageCacheBytes { get; set; }

    /// <summary>GPU 保留层离屏纹理缓存字节上限（默认 32 MiB）。</summary>
    public long? MaxGpuLayerCacheBytes { get; set; }

    /// <summary>软件光栅化 mip 图片缓存字节上限（默认 64 MiB）。</summary>
    public long? MaxRasterImageCacheBytes { get; set; }

    /// <summary>字形掩码 LRU 缓存字节上限（默认 8 MiB）。</summary>
    public long? MaxGlyphCacheBytes { get; set; }

    /// <summary>复制当前配置快照。</summary>
    public RenderCacheOptions Clone() => new()
    {
        MaxGpuResourceBytes = MaxGpuResourceBytes,
        MaxGpuImageCacheBytes = MaxGpuImageCacheBytes,
        MaxGpuLayerCacheBytes = MaxGpuLayerCacheBytes,
        MaxRasterImageCacheBytes = MaxRasterImageCacheBytes,
        MaxGlyphCacheBytes = MaxGlyphCacheBytes,
    };
}

/// <summary>
/// 渲染后端当前资源缓存占用与预算统计（供 DevTools <c>Resources.getMemory</c> 与运行时监控读取）。
/// </summary>
public readonly record struct RenderCacheMetrics
{
    /// <summary>GPU/离屏纹理类缓存当前总字节数（图片纹理 + 保留层纹理）；无 GPU 纹理的后端为 null。</summary>
    public long? TotalTextureBytes { get; init; }

    /// <summary>图片纹理 / mip 缓存当前占用字节数。</summary>
    public long ImageCacheBytes { get; init; }

    /// <summary>图片纹理 / mip 缓存预算上限字节数。</summary>
    public long ImageCacheBudgetBytes { get; init; }

    /// <summary>GPU 保留层缓存当前占用字节数。</summary>
    public long RetainedLayerBytes { get; init; }

    /// <summary>GPU 保留层缓存预算上限字节数。</summary>
    public long RetainedLayerBudgetBytes { get; init; }

    /// <summary>字形掩码缓存当前占用字节数。</summary>
    public long GlyphCacheBytes { get; init; }

    /// <summary>字形掩码缓存预算上限字节数。</summary>
    public long GlyphCacheBudgetBytes { get; init; }
}
