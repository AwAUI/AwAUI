using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;

namespace AwAUI.Render.Rhi;

/// <summary>
/// GPU 设备（design/02 的接缝③、design/03「RHI 保持极小」）。只覆盖 2D 渲染器实际需要的子集：
/// 纹理（RGBA8 / BGRA8 / A8）、帧内上传环、少量以枚举标识的固定管线、渲染通道、交换链呈现与回读。
/// 不是通用的图形 API 抽象：没有着色器对象、顶点布局或描述符集，每种图形 API 自带固定管线的着色器。
/// <para>
/// 线程模型：一个设备同一时间只被一个线程使用（渲染线程）；命令列表按创建顺序提交。
/// 用抽象类而不是接口，以便日后追加带默认实现的成员（design/11）。
/// </para>
/// </summary>
public abstract class GpuDevice : IDisposable
{
    /// <summary>设备名（诊断用），例如 "Apple M2"。</summary>
    public abstract string Name { get; }

    /// <summary>图形 API 名（诊断用），例如 "Metal"。</summary>
    public abstract string Api { get; }

    public abstract GpuCapabilities Capabilities { get; }

    /// <summary>
    /// 一次 <see cref="GpuCommandList.UploadTexture"/> 调用的固定开销，折合成多上传多少像素。
    /// 图集据此决定把零散的脏矩形合并到什么程度：调用便宜的 API 用小值少传数据，调用昂贵的 API 用大值少调用。
    /// </summary>
    public virtual int TextureUploadCallCost => 2048;

    /// <summary>
    /// 纹理是否仍可能被在途 GPU 提交读取。返回 true 时，<see cref="GpuCommandList.UploadTextureImmediate"/> 的 CPU 立即写必须等待或避免覆盖；
    /// 上传按命令队列排序的后端永远返回 false。
    /// </summary>
    public virtual bool IsTextureInUse(GpuTexture texture) => false;

    /// <summary>创建纹理。内容未定义，渲染目标在第一次以 <see cref="GpuLoadAction.Clear"/> 开始的通道里初始化。</summary>
    public abstract GpuTexture CreateTexture(in GpuTextureDesc desc);

    /// <summary>
    /// 为原生表面创建交换链。表面不提供本 API 能用的形态（例如 Metal 需要 CAMetalLayer）时抛出 <see cref="NotSupportedException"/>。
    /// </summary>
    public abstract GpuSwapchain CreateSwapchain(NativeSurface surface);

    /// <summary>
    /// 开始录制一组命令（通常一帧一个）。在 <see cref="GpuCommandList.Submit"/> 之前，它分配的上传数据一直有效；
    /// 设备在内部限制同时在 GPU 上执行的命令列表数量，必要时这里会等待最早的一个完成。
    /// </summary>
    public abstract GpuCommandList BeginCommands();

    /// <summary>等待已提交的全部命令执行完毕。</summary>
    public abstract void WaitIdle();

    /// <summary>
    /// 回收已完成提交的命令缓冲与空闲上传缓冲以降低显存占用。
    /// <paramref name="aggressive"/> 为 <c>true</c> 时等待全部在途帧完成并释放全部空闲临时缓冲。
    /// </summary>
    public virtual void TrimMemory(bool aggressive = false) { }

    /// <summary>设备丢失（驱动重置、外接显卡拔出等）。之后应丢弃全部设备资源并重建设备。</summary>
    public event Action? DeviceLost;

    protected void OnDeviceLost() => DeviceLost?.Invoke();

    /// <summary>
    /// 查询本 GPU 设备的外部纹理零拷贝互操作能力（design/33 D64–D65）。不支持互操作时返回 null。
    /// </summary>
    public virtual GpuDeviceInteropInfo? GetInteropInfo() => null;

    /// <summary>
    /// 将外部 GPU 纹理句柄零拷贝导入为可采样 <see cref="GpuTexture"/>。不支持的句柄类型或参数非法时抛出 <see cref="GpuInteropException"/>。
    /// </summary>
    public virtual GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
        => throw new GpuInteropException($"GPU backend '{Api}' does not support importing external texture handle kind '{desc.HandleKind}'.");

    public abstract void Dispose();
}

/// <summary>GPU 设备的外部纹理互操作元数据（适配器标识与支持的句柄/同步集合）。</summary>
public sealed class GpuDeviceInteropInfo
{
    public GpuDeviceInteropInfo(
        IReadOnlyList<ExternalGpuHandleKind> supportedHandleKinds,
        IReadOnlyList<ExternalGpuSyncKind> supportedSyncKinds,
        ReadOnlyMemory<byte> adapterLuid = default,
        ReadOnlyMemory<byte> deviceUuid = default,
        nint nativeDeviceHandle = 0)
    {
        SupportedHandleKinds = supportedHandleKinds ?? Array.Empty<ExternalGpuHandleKind>();
        SupportedSyncKinds = supportedSyncKinds ?? Array.Empty<ExternalGpuSyncKind>();
        AdapterLuid = adapterLuid;
        DeviceUuid = deviceUuid;
        NativeDeviceHandle = nativeDeviceHandle;
    }

    public IReadOnlyList<ExternalGpuHandleKind> SupportedHandleKinds { get; }
    public IReadOnlyList<ExternalGpuSyncKind> SupportedSyncKinds { get; }
    public ReadOnlyMemory<byte> AdapterLuid { get; }
    public ReadOnlyMemory<byte> DeviceUuid { get; }
    public nint NativeDeviceHandle { get; }
}

/// <summary>设备能力与限制。</summary>
public sealed class GpuCapabilities
{
    public GpuCapabilities(int maxTextureSize, bool supportsGpuTimestamps,
        bool supportsFramebufferFetch = false,
        bool supportsFusedFilterLayer = false,
        bool supportsSpecializedPipelines = false,
        bool supportsPerspectiveQuad = false,
        bool supportsCapsuleQuad = false,
        bool supportsMaxBlend = false)
    {
        MaxTextureSize = maxTextureSize;
        SupportsGpuTimestamps = supportsGpuTimestamps;
        SupportsFramebufferFetch = supportsFramebufferFetch;
        SupportsFusedFilterLayer = supportsFusedFilterLayer;
        SupportsSpecializedPipelines = supportsSpecializedPipelines;
        SupportsPerspectiveQuad = supportsPerspectiveQuad;
        SupportsCapsuleQuad = supportsCapsuleQuad;
        SupportsMaxBlend = supportsMaxBlend;
    }

    /// <summary>二维纹理的最大边长（像素）。</summary>
    public int MaxTextureSize { get; }

    /// <summary><see cref="GpuSubmission.GpuTime"/> 是否可用。</summary>
    public bool SupportsGpuTimestamps { get; }

    /// <summary>是否支持片上帧缓冲直读（如 Apple Silicon Metal <c>[[color(0)]]</c>）：支持时读目标混合无需 <c>DstCopy</c>。</summary>
    public bool SupportsFramebufferFetch { get; }

    /// <summary>是否支持将滤镜尾部的 <c>Upsample</c> / <c>ColorMatrix</c> 融合进 <see cref="QuadShape.Layer"/> 合成，以及可分离降采样。</summary>
    public bool SupportsFusedFilterLayer { get; }

    /// <summary>是否支持特化管线（<see cref="GpuPipelineKind.QuadFast"/> / <see cref="GpuPipelineKind.QuadFilter"/> / <see cref="GpuPipelineKind.QuadGlass"/>）。</summary>
    public bool SupportsSpecializedPipelines { get; }

    /// <summary>是否支持纯色矩形和 A8 掩码的精简管线 <see cref="GpuPipelineKind.QuadSolid"/>。</summary>
    public bool SupportsSolidQuads { get; init; }

    /// <summary>是否支持 <see cref="GpuPipelineKind.PerspectiveQuad"/> 透视投影四边形管线（design/33 D63）。</summary>
    public bool SupportsPerspectiveQuad { get; }

    /// <summary>是否支持 <see cref="QuadShape.Capsule"/> GPU 解析旋转胶囊线段快路径。</summary>
    public bool SupportsCapsuleQuad { get; }

    /// <summary>是否支持 <see cref="GpuBlendState.Max"/> 混合状态（用于 R8 覆盖率图层联合渲染半透明描边）。</summary>
    public bool SupportsMaxBlend { get; }

    /// <summary>支持按批次共享裁剪、颜色与半径的紧凑圆实例流。</summary>
    public bool SupportsCircleRuns { get; init; }

    /// <summary>支持 <see cref="QuadShape.Capsule"/> 在 <c>Extra.Z</c> 编码平头/方头（Butt/Square）线帽解析覆盖率。</summary>
    public bool SupportsSegmentCapQuad { get; init; }

    /// <summary>支持按批次共享裁剪、颜色与半径的紧凑胶囊线段实例流（<see cref="GpuPipelineKind.CapsuleRun"/>）。</summary>
    public bool SupportsCapsuleRuns { get; init; }

    /// <summary>是否支持双源混合（<see cref="GpuPipelineKind.QuadLcd"/> 与 <see cref="GpuBlendState.LcdDualSource"/>），用于 GPU LCD 子像素抗锯齿文字渲染。</summary>
    public bool SupportsDualSourceBlend { get; init; }

    /// <summary>是否支持 <see cref="GpuPipelineKind.TriangleMesh"/> 三角形网格管线（<see cref="DrawOp.DrawVertices"/>，#324）。</summary>
    public bool SupportsTriangleMesh { get; init; }
}
