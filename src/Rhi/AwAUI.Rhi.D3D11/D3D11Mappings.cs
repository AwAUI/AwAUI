using System;
using System.Buffers.Binary;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.D3D11.Interop;

namespace AwAUI.Rhi.D3D11;

/// <summary>
/// RHI 枚举到 D3D11 状态的映射（纯逻辑，单元测试直接覆盖）。
/// 语义与 Metal 参考实现一一对应：<see cref="GpuBlendState.PremultipliedOver"/> 是
/// src + dst·(1 − src.a)；采样器一律钳制到边缘。
/// </summary>
internal static class D3D11Mappings
{
    /// <summary>RHI 纹理格式对应的 DXGI_FORMAT（同时也用于 SRV 与 RTV 的完整资源视图）。</summary>
    public static int ToDxgiFormat(GpuTextureFormat format)
    {
        switch (format)
        {
            case GpuTextureFormat.Rgba8Unorm: return D3D11Constants.DxgiFormatR8G8B8A8Unorm;
            case GpuTextureFormat.Bgra8Unorm: return D3D11Constants.DxgiFormatB8G8R8A8Unorm;
            case GpuTextureFormat.R8Unorm: return D3D11Constants.DxgiFormatR8Unorm;
            case GpuTextureFormat.Rgba16Float: return D3D11Constants.DxgiFormatR16G16B16A16Float;
            default: throw new System.ArgumentOutOfRangeException(nameof(format));
        }
    }

    /// <summary>外部 GPU 像素格式到 RHI 纹理格式的映射。</summary>
    public static GpuTextureFormat ToGpuTextureFormat(ExternalGpuPixelFormat format)
    {
        switch (format)
        {
            case ExternalGpuPixelFormat.Rgba8Unorm: return GpuTextureFormat.Rgba8Unorm;
            case ExternalGpuPixelFormat.Bgra8Unorm: return GpuTextureFormat.Bgra8Unorm;
            case ExternalGpuPixelFormat.Rgba16Float: return GpuTextureFormat.Rgba16Float;
            default: throw new GpuInteropException($"Unsupported external pixel format '{format}'.");
        }
    }

    /// <summary>将 DXGI 适配器 LUID（LowPart/HighPart）序列化为 8 字节小端字节数组。</summary>
    public static byte[] EncodeAdapterLuid(uint lowPart, int highPart)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), lowPart);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), highPart);
        return bytes;
    }

    /// <summary>渲染目标格式是否可以用作 DXGI 翻转模型交换链的后备缓冲（只支持 BGRA8）。</summary>
    public static bool IsSwapchainFormat(GpuTextureFormat format) => format == GpuTextureFormat.Bgra8Unorm;

    /// <summary>
    /// 实际创建的 DXGI 格式。RHI 的 <see cref="GpuTextureFormat.R8Unorm"/>（掩码 / 字形图集）直接以原生
    /// <c>DXGI_FORMAT_R8_UNORM</c> 创建，避免 CPU 4× 展开为 RGBA8 及 4× 显存/PCIe 带宽开销；
    /// D3D11 规范保证 <c>R8_UNORM</c> SRV 绑定到 <c>Texture2D&lt;float4&gt;</c> 时硬件按 <c>(r, 0, 0, 1)</c> 读取，
    /// 与 Metal 的 <c>texture2d&lt;float&gt;</c> 语义完全一致。
    /// </summary>
    public static int ToPhysicalDxgiFormat(GpuTextureFormat format) => ToDxgiFormat(format);

    /// <summary>把一行 R8 覆盖率展开为 RGBA8（与 R8_UNORM 被当作 float4 读取时的硬件默认值一致：r, 0, 0, 1）。</summary>
    public static void ExpandMaskRow(ReadOnlySpan<byte> source, Span<byte> destination, int width)
    {
        for (int x = 0; x < width; x++)
        {
            byte r = x < source.Length ? source[x] : (byte)0;
            int d = x * 4;
            destination[d] = r;
            destination[d + 1] = 0;
            destination[d + 2] = 0;
            destination[d + 3] = 255;
        }
    }

    /// <summary>从 RGBA8 掩码读回一行 R8（取 R 通道），与 <see cref="ExpandMaskRow"/> 互逆。</summary>
    public static void CollapseMaskRow(ReadOnlySpan<byte> source, Span<byte> destination, int width)
    {
        for (int x = 0; x < width; x++)
            destination[x] = 4 * x < source.Length ? source[4 * x] : (byte)0;
    }

    /// <summary>固定功能混合状态。Replace 关闭混合；PremultipliedOver 为 ONE / INV_SRC_ALPHA；Max 为 ONE / ONE + BLEND_OP_MAX。</summary>
    public static D3D11BlendDesc CreateBlendDesc(GpuBlendState state)
    {
        var desc = default(D3D11BlendDesc);
        desc.AlphaToCoverageEnable = 0;
        desc.IndependentBlendEnable = 0;
        desc.RenderTarget0.RenderTargetWriteMask = D3D11Constants.ColorWriteEnableAll;
        if (state == GpuBlendState.PremultipliedOver)
        {
            desc.RenderTarget0.BlendEnable = 1;
            desc.RenderTarget0.SrcBlend = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlend = D3D11Constants.BlendInvSrcAlpha;
            desc.RenderTarget0.BlendOp = D3D11Constants.BlendOpAdd;
            desc.RenderTarget0.SrcBlendAlpha = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlendAlpha = D3D11Constants.BlendInvSrcAlpha;
            desc.RenderTarget0.BlendOpAlpha = D3D11Constants.BlendOpAdd;
        }
        else if (state == GpuBlendState.Max)
        {
            desc.RenderTarget0.BlendEnable = 1;
            desc.RenderTarget0.SrcBlend = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlend = D3D11Constants.BlendOne;
            desc.RenderTarget0.BlendOp = D3D11Constants.BlendOpMax;
            desc.RenderTarget0.SrcBlendAlpha = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlendAlpha = D3D11Constants.BlendOne;
            desc.RenderTarget0.BlendOpAlpha = D3D11Constants.BlendOpMax;
        }
        else if (state == GpuBlendState.LcdDualSource)
        {
            desc.RenderTarget0.BlendEnable = 1;
            desc.RenderTarget0.SrcBlend = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlend = D3D11Constants.BlendInvSrc1Color;
            desc.RenderTarget0.BlendOp = D3D11Constants.BlendOpAdd;
            desc.RenderTarget0.SrcBlendAlpha = D3D11Constants.BlendOne;
            desc.RenderTarget0.DestBlendAlpha = D3D11Constants.BlendInvSrc1Alpha;
            desc.RenderTarget0.BlendOpAlpha = D3D11Constants.BlendOpAdd;
        }
        return desc;
    }

    /// <summary>光栅化状态：实心填充、不剔除、启用裁剪矩形、关闭深度测试相关特性。</summary>
    public static D3D11RasterizerDesc CreateRasterizerDesc()
    {
        return new D3D11RasterizerDesc
        {
            FillMode = D3D11Constants.FillSolid,
            CullMode = D3D11Constants.CullNone,
            FrontCounterClockwise = 0,
            DepthBias = 0,
            DepthBiasClamp = 0,
            SlopeScaledDepthBias = 0,
            DepthClipEnable = 1,
            ScissorEnable = 1,
            MultisampleEnable = 0,
            AntialiasedLineEnable = 0,
        };
    }

    /// <summary>采样器状态：钳制到边缘；Quad 管线按整数纹素读取，过滤器只影响将来可能加入的采样管线。</summary>
    public static D3D11SamplerDesc CreateSamplerDesc(GpuSamplerFilter filter)
    {
        return new D3D11SamplerDesc
        {
            Filter = filter == GpuSamplerFilter.Linear
                ? D3D11Constants.FilterMinMagMipLinear
                : D3D11Constants.FilterMinMagMipPoint,
            AddressU = D3D11Constants.TextureAddressClamp,
            AddressV = D3D11Constants.TextureAddressClamp,
            AddressW = D3D11Constants.TextureAddressClamp,
            MipLODBias = 0,
            MaxAnisotropy = 1,
            ComparisonFunc = D3D11Constants.ComparisonAlways,
            BorderColor0 = 0,
            BorderColor1 = 0,
            BorderColor2 = 0,
            BorderColor3 = 0,
            MinLOD = 0,
            MaxLOD = float.MaxValue,
        };
    }

    /// <summary>向上对齐（alignment 为 2 的幂）。</summary>
    public static int AlignUp(int value, int alignment) => (value + alignment - 1) & ~(alignment - 1);

    /// <summary>清屏色按 Metal 参考实现预乘（RGB 乘以 alpha，alpha 钳制到 [0,1]）。</summary>
    public static void PremultiplyClearColor(Color color, Span<float> destination)
    {
        float a = Clamp01(color.A);
        destination[0] = Clamp01(color.R) * a;
        destination[1] = Clamp01(color.G) * a;
        destination[2] = Clamp01(color.B) * a;
        destination[3] = a;
    }

    static float Clamp01(float value) => value < 0 ? 0 : value > 1 ? 1 : value;
}
