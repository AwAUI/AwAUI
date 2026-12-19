using System;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles;

/// <summary>GL 纹理存储格式（内部格式 + 上传 / 回读用的外部格式与类型）。</summary>
internal readonly struct GlTextureFormat
{
    public GlTextureFormat(int internalFormat, uint format, uint type, int bytesPerPixel)
    {
        InternalFormat = internalFormat;
        Format = format;
        Type = type;
        BytesPerPixel = bytesPerPixel;
    }

    /// <summary>GL 内部格式（<c>glTexImage2D</c> 的 internalformat）。</summary>
    public int InternalFormat { get; }

    /// <summary>外部像素格式（上传 / 回读）。</summary>
    public uint Format { get; }

    /// <summary>外部像素类型。</summary>
    public uint Type { get; }

    /// <summary>每像素字节数（逻辑格式的字节序，与 <see cref="GpuTextureFormat"/> 一致）。</summary>
    public int BytesPerPixel { get; }
}

/// <summary>固定功能混合状态到 <c>glBlendFuncSeparate</c> 的映射。</summary>
internal readonly struct GlBlendState
{
    public GlBlendState(bool enabled, uint sourceRgb, uint destinationRgb, uint sourceAlpha, uint destinationAlpha, uint equation)
    {
        Enabled = enabled;
        SourceRgb = sourceRgb;
        DestinationRgb = destinationRgb;
        SourceAlpha = sourceAlpha;
        DestinationAlpha = destinationAlpha;
        Equation = equation;
    }

    public bool Enabled { get; }
    public uint SourceRgb { get; }
    public uint DestinationRgb { get; }
    public uint SourceAlpha { get; }
    public uint DestinationAlpha { get; }
    public uint Equation { get; }
}

/// <summary>
/// 格式、采样与混合状态的映射表（纯逻辑，可单元测试）。与 Metal 后端语义一致：
/// <list type="bullet">
/// <item>全部纹理内部存储为内存序 RGBA（<c>GL_RGBA8</c>）或单通道（<c>GL_R8</c>）；BGRA8 的逻辑字节序在上传 / 回读时转换，
/// 或经 <c>EXT_texture_format_BGRA8888</c> 直接上传。</item>
/// <item>颜色一律预乘；<see cref="GpuBlendState.PremultipliedOver"/> 是 <c>(ONE, ONE_MINUS_SRC_ALPHA)</c>。</item>
/// <item>采样器一律钳制到边缘、无 mipmap。</item>
/// </list>
/// </summary>
internal static class GlesFormats
{
    /// <summary>纹理的内部存储格式。</summary>
    public static GlTextureFormat Storage(GpuTextureFormat format) => format switch
    {
        GpuTextureFormat.Rgba8Unorm => new GlTextureFormat((int)GL_RGBA8, GL_RGBA, GL_UNSIGNED_BYTE, 4),
        GpuTextureFormat.Bgra8Unorm => new GlTextureFormat((int)GL_RGBA8, GL_RGBA, GL_UNSIGNED_BYTE, 4),
        GpuTextureFormat.R8Unorm => new GlTextureFormat((int)GL_R8, GL_RED, GL_UNSIGNED_BYTE, 1),
        GpuTextureFormat.Rgba16Float => new GlTextureFormat((int)GL_RGBA16F, GL_RGBA, GL_HALF_FLOAT, 8),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static GpuTextureFormat ToGpuTextureFormat(ExternalGpuPixelFormat format) => format switch
    {
        ExternalGpuPixelFormat.Rgba8Unorm => GpuTextureFormat.Rgba8Unorm,
        ExternalGpuPixelFormat.Bgra8Unorm => GpuTextureFormat.Bgra8Unorm,
        ExternalGpuPixelFormat.Rgba16Float => GpuTextureFormat.Rgba16Float,
        _ => throw new GpuInteropException($"Unsupported external pixel format '{format}'."),
    };

    public static int ToDrmFourcc(ExternalGpuPixelFormat format) => format switch
    {
        ExternalGpuPixelFormat.Rgba8Unorm => EglConstants.DRM_FORMAT_ABGR8888,
        ExternalGpuPixelFormat.Bgra8Unorm => EglConstants.DRM_FORMAT_ARGB8888,
        ExternalGpuPixelFormat.Rgba16Float => EglConstants.DRM_FORMAT_ABGR16161616F,
        _ => throw new GpuInteropException($"Unsupported external pixel format '{format}' for DMA-BUF."),
    };

    /// <summary>上传该格式像素时使用的外部格式。BGRA8 在支持扩展时用 <c>GL_BGRA_EXT</c>，否则先交换 R/B。</summary>
    public static uint UploadFormat(GpuTextureFormat format, bool supportsBgra) => format switch
    {
        GpuTextureFormat.Rgba8Unorm => GL_RGBA,
        GpuTextureFormat.Bgra8Unorm => supportsBgra ? GL_BGRA_EXT : GL_RGBA,
        GpuTextureFormat.R8Unorm => GL_RED,
        GpuTextureFormat.Rgba16Float => GL_RGBA,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>上传前是否需要在 CPU 上把 BGRA 像素交换为 RGBA（没有 BGRA 扩展时）。</summary>
    public static bool RequiresBgraToRgbaSwap(GpuTextureFormat format, bool supportsBgra) =>
        format == GpuTextureFormat.Bgra8Unorm && !supportsBgra;

    /// <summary>固定功能混合状态。片元着色器输出预乘颜色。</summary>
    public static GlBlendState Blend(GpuBlendState state) => state switch
    {
        GpuBlendState.Replace => new GlBlendState(false, GL_ONE, GL_ZERO, GL_ONE, GL_ZERO, GL_FUNC_ADD),
        GpuBlendState.PremultipliedOver => new GlBlendState(true, GL_ONE, GL_ONE_MINUS_SRC_ALPHA, GL_ONE, GL_ONE_MINUS_SRC_ALPHA, GL_FUNC_ADD),
        // GLES 设备不声明 SupportsMaxBlend / SupportsDualSourceBlend，渲染器不会请求这两种状态
        GpuBlendState.Max or GpuBlendState.LcdDualSource =>
            throw new NotSupportedException($"The OpenGL ES backend does not support the {state} blend state."),
        _ => throw new ArgumentOutOfRangeException(nameof(state)),
    };

    /// <summary>采样器过滤模式。</summary>
    public static uint SamplerFilter(GpuSamplerFilter filter) => filter switch
    {
        GpuSamplerFilter.Nearest => GL_NEAREST,
        GpuSamplerFilter.Linear => GL_LINEAR,
        _ => throw new ArgumentOutOfRangeException(nameof(filter)),
    };

    /// <summary>每像素字节数（逻辑字节序）。</summary>
    public static int BytesPerPixel(GpuTextureFormat format) => GpuTexture.BytesPerPixel(format);

    /// <summary>把 CPU 上的 BGRA 像素就地 / 换缓冲交换为 RGBA（每像素 4 字节，长度须为 4 的倍数）。</summary>
    public static void SwapRedBlue(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (source.Length != destination.Length) throw new ArgumentException("Source and destination must be the same length.", nameof(destination));
        for (int i = 0; i + 3 < source.Length; i += 4)
        {
            destination[i] = source[i + 2];
            destination[i + 1] = source[i + 1];
            destination[i + 2] = source[i];
            destination[i + 3] = source[i + 3];
        }
    }

    /// <summary>
    /// 把 <c>glReadPixels</c> 读到的紧密 RGBA 行转换为纹理格式的逻辑字节序。
    /// 行方向不变：GL 的第 0 行就是逻辑上的第 0 行（见 <see cref="GlesCoordinates"/> 的说明）。
    /// </summary>
    public static void ConvertReadbackRow(ReadOnlySpan<byte> rgba, Span<byte> destination, int width, GpuTextureFormat format)
    {
        switch (format)
        {
            case GpuTextureFormat.Rgba8Unorm:
                rgba.Slice(0, width * 4).CopyTo(destination);
                break;
            case GpuTextureFormat.Bgra8Unorm:
                SwapRedBlue(rgba.Slice(0, width * 4), destination);
                break;
            case GpuTextureFormat.R8Unorm:
                for (int x = 0; x < width; x++) destination[x] = rgba[x * 4];
                break;
            case GpuTextureFormat.Rgba16Float:
                rgba.Slice(0, width * 8).CopyTo(destination);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    /// <summary>用 GL 的字节序重新解释 <c>glReadPixels</c> 返回的格式时，是否与逻辑 RGBA 相同。</summary>
    public static bool IsReadbackFormatRgba(uint readFormat) => readFormat == GL_RGBA;
}
