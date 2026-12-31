using System;

namespace AwAUI.Render.Rhi;

/// <summary>纹理像素格式。全部为 8 位无符号归一化、非 sRGB 编码（与 design/13 的 sRGB 编码空间混合一致）。</summary>
public enum GpuTextureFormat : byte
{
    /// <summary>内存顺序 R, G, B, A。离屏目标、图层与渐变查找表使用。</summary>
    Rgba8Unorm,
    /// <summary>内存顺序 B, G, R, A。多数交换链的原生格式。</summary>
    Bgra8Unorm,
    /// <summary>单通道 8 位（覆盖率掩码、字形图集）。着色器读到的是 (r, 0, 0, 1)。</summary>
    R8Unorm,
    /// <summary>半精度浮点 RGBA（外部 HDR / 线性 3D 表面互操作，每像素 8 字节）。</summary>
    Rgba16Float,
}

[Flags]
public enum GpuTextureUsage : byte
{
    None = 0,
    /// <summary>可在着色器中读取。</summary>
    Sampled = 1,
    /// <summary>可作为渲染通道的颜色附件。</summary>
    RenderTarget = 2,
}

/// <summary>纹理描述。</summary>
public readonly struct GpuTextureDesc
{
    public GpuTextureDesc(int width, int height, GpuTextureFormat format, GpuTextureUsage usage, string? label = null)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        Width = width;
        Height = height;
        Format = format;
        Usage = usage;
        Label = label;
    }

    public int Width { get; }
    public int Height { get; }
    public GpuTextureFormat Format { get; }
    public GpuTextureUsage Usage { get; }

    /// <summary>调试标签（GPU 调试工具中可见）。</summary>
    public string? Label { get; }
}

/// <summary>采样器：一律钳制到边缘。</summary>
public enum GpuSamplerFilter : byte
{
    Nearest,
    Linear,
}

/// <summary>
/// 固定管线。每种图形 API 为每个值提供手写的着色器（design/03 D10），实例数据格式由 RHI 统一规定。
/// </summary>
public enum GpuPipelineKind : byte
{
    /// <summary>2D 四边形通用管线：实例格式见 <see cref="GpuQuadInstance"/>，常量见 <see cref="GpuQuadUniforms"/>。</summary>
    Quad,
    /// <summary>无解析阴影 / 无高级混合 / 无滤镜的轻量常规管线（仅在 <see cref="GpuCapabilities.SupportsSpecializedPipelines"/> 为真时使用）。</summary>
    QuadFast,
    /// <summary>纯滤镜通道专用管线（仅在 <see cref="GpuCapabilities.SupportsSpecializedPipelines"/> 为真时使用）。</summary>
    QuadFilter,
    /// <summary>片上帧缓冲直读混合管线（仅在 <see cref="GpuCapabilities.SupportsFramebufferFetch"/> 为真时使用，零 DstCopy）。</summary>
    QuadFramebufferFetch,
    /// <summary>4 顶点齐次透视投影纹理四边形管线（CSS 3D 透视图层，design/33 D63；实例格式见 <see cref="GpuPerspectiveQuadInstance"/>）。</summary>
    PerspectiveQuad,
    /// <summary>液态玻璃专用滤镜管线（仅在支持特化管线时使用）。</summary>
    QuadGlass,
    /// <summary>每批 3 个 float4（裁剪、预乘颜色、半径），随后每实例 1 个 float4（设备空间 LTRB）。</summary>
    CircleRun,
    /// <summary>LCD 子像素抗锯齿字形双源混合管线（RGBA8 三通道掩码 + 双源逐通道混合）。</summary>
    QuadLcd,
    /// <summary>每批 3 个 float4（裁剪、预乘颜色、半径与线帽），随后每实例 1 个 float4（设备空间线段 ax,ay,bx,by）。</summary>
    CapsuleRun,
    /// <summary>仅含纯色矩形、抗锯齿圆角矩形和未拉伸的 A8 掩码，无额外裁剪。实例布局与 QuadFast 相同。</summary>
    QuadSolid,
    /// <summary>3 顶点三角形网格管线（<see cref="DrawOp.DrawVertices"/>，#324；实例格式见 <see cref="GpuTriangleInstance"/>）。</summary>
    TriangleMesh,
}

/// <summary>固定功能混合状态。片元着色器输出预乘颜色。</summary>
public enum GpuBlendState : byte
{
    /// <summary>直接写入（不混合）。</summary>
    Replace,
    /// <summary>预乘 alpha 的 SrcOver：dst = src + dst·(1 − src.a)。</summary>
    PremultipliedOver,
    /// <summary>按通道取最大值：dst = max(src, dst)（用于 R8 覆盖率图层的无重叠联合合成）。</summary>
    Max,
    /// <summary>LCD 双源混合：dst.rgb = src0.rgb + dst.rgb·(1 − src1.rgb)，dst.a = src0.a + dst.a·(1 − src1.a)。</summary>
    LcdDualSource,
}

/// <summary>渲染通道开始时如何处理附件已有内容。</summary>
public enum GpuLoadAction : byte
{
    /// <summary>保留已有内容。</summary>
    Load,
    /// <summary>以清屏色填满。</summary>
    Clear,
    /// <summary>内容未定义（调用方会覆盖全部像素）。</summary>
    DontCare,
}

/// <summary>GPU 资源的封闭基类（直接子类固定为 <see cref="GpuTexture"/>、<see cref="GpuBuffer"/>、<see cref="GpuSwapchain"/>）。</summary>
public closed class GpuResource : IDisposable
{
    public bool IsDisposed { get; private set; }

    public void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        Release();
    }

    protected abstract void Release();
}

/// <summary>二维纹理。</summary>
public abstract class GpuTexture : GpuResource
{
    protected GpuTexture(int width, int height, GpuTextureFormat format, GpuTextureUsage usage)
    {
        Width = width;
        Height = height;
        Format = format;
        Usage = usage;
    }

    public int Width { get; }
    public int Height { get; }
    public PixelSize Size => new(Width, Height);
    public GpuTextureFormat Format { get; }
    public GpuTextureUsage Usage { get; }

    public static int BytesPerPixel(GpuTextureFormat format) => format switch
    {
        GpuTextureFormat.R8Unorm => 1,
        GpuTextureFormat.Rgba16Float => 8,
        _ => 4,
    };
}

/// <summary>GPU 缓冲（目前只由设备的上传环创建）。</summary>
public abstract class GpuBuffer : GpuResource
{
    protected GpuBuffer(int length) => Length = length;
    public int Length { get; }
}

/// <summary>缓冲中的一段（例如一帧的实例数据）。只在分配它的命令列表执行完毕之前有效。</summary>
public readonly struct GpuBufferRange
{
    public GpuBufferRange(GpuBuffer buffer, int offset, int length)
    {
        Buffer = buffer;
        Offset = offset;
        Length = length;
    }

    public GpuBuffer Buffer { get; }
    public int Offset { get; }
    public int Length { get; }
}

/// <summary>
/// 交换链：窗口表面的一组可轮换的图像。每帧 <see cref="AcquireNextTexture"/> → 渲染 → <see cref="GpuCommandList.Present"/> → 提交。
/// 取得的纹理只在本帧有效，内容在取得时未定义（每帧都要写满整个目标：直接重画，或只重画保留的窗口副本再整张复制过来）。
/// </summary>
public abstract class GpuSwapchain : GpuResource
{
    public abstract PixelSize Size { get; }
    public abstract GpuTextureFormat Format { get; }

    /// <summary>改变图像尺寸（窗口大小或缩放变化后）。</summary>
    public abstract void Resize(PixelSize size);

    /// <summary>取得下一张可绘制的图像；表面不可用（尺寸为 0、窗口不可见等）时返回 null，调用方跳过本帧。</summary>
    public abstract GpuTexture? AcquireNextTexture();

    /// <summary>
    /// 在本帧 <see cref="AcquireNextTexture"/> 之前提示交换链本帧是否需要从可绘制纹理读取像素（例如 <c>backdrop-filter</c>
    /// 或设备不支持片上 Framebuffer Fetch 时的读目标混合）。Metal 可借此在常规帧开启 <c>framebufferOnly = true</c>
    /// 以启用 Apple TBDR 无损帧缓冲压缩与片上 Tile 内存优化。
    /// </summary>
    public virtual void PrepareForFrame(bool needsFramebufferRead) { }

    /// <summary>
    /// 取得的图像能否作为 <see cref="GpuCommandList.CopyTexture"/> 的源与目标。不能时（例如 <c>framebufferOnly</c> 的 Metal
    /// 可绘制纹理）整块搬入画面要经过一个渲染通道。
    /// </summary>
    public virtual bool SupportsCopy => false;
}
