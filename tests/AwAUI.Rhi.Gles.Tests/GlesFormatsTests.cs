using System;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Gles.Interop;
using static AwAUI.Rhi.Gles.Interop.GlConstants;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>格式、采样与混合状态映射表。</summary>
public class GlesFormatsTests
{
    [Theory]
    [InlineData(GpuTextureFormat.Rgba8Unorm, 0x8058, 4)]
    [InlineData(GpuTextureFormat.Bgra8Unorm, 0x8058, 4)]
    [InlineData(GpuTextureFormat.R8Unorm, 0x8229, 1)]
    public void Storage_formats_match_gles3_internal_formats(GpuTextureFormat format, int internalFormat, int bytesPerPixel)
    {
        var storage = GlesFormats.Storage(format);
        Assert.Equal(internalFormat, storage.InternalFormat);
        Assert.Equal(bytesPerPixel, storage.BytesPerPixel);
        Assert.Equal(bytesPerPixel, GlesFormats.BytesPerPixel(format));
        Assert.Equal(GL_UNSIGNED_BYTE, storage.Type);
    }

    [Fact]
    public void Rgba_and_r8_use_their_upload_formats()
    {
        Assert.Equal(GL_RGBA, GlesFormats.UploadFormat(GpuTextureFormat.Rgba8Unorm, supportsBgra: false));
        Assert.Equal(GL_RGBA, GlesFormats.UploadFormat(GpuTextureFormat.Rgba8Unorm, supportsBgra: true));
        Assert.Equal(GL_RED, GlesFormats.UploadFormat(GpuTextureFormat.R8Unorm, supportsBgra: false));
    }

    [Fact]
    public void Bgra_is_uploaded_directly_only_with_the_extension()
    {
        Assert.Equal(GL_BGRA_EXT, GlesFormats.UploadFormat(GpuTextureFormat.Bgra8Unorm, supportsBgra: true));
        Assert.Equal(GL_RGBA, GlesFormats.UploadFormat(GpuTextureFormat.Bgra8Unorm, supportsBgra: false));

        Assert.False(GlesFormats.RequiresBgraToRgbaSwap(GpuTextureFormat.Bgra8Unorm, supportsBgra: true));
        Assert.True(GlesFormats.RequiresBgraToRgbaSwap(GpuTextureFormat.Bgra8Unorm, supportsBgra: false));
        Assert.False(GlesFormats.RequiresBgraToRgbaSwap(GpuTextureFormat.Rgba8Unorm, supportsBgra: false));
    }

    [Fact]
    public void Replace_disables_blending()
    {
        var blend = GlesFormats.Blend(GpuBlendState.Replace);
        Assert.False(blend.Enabled);
        Assert.Equal(GL_FUNC_ADD, blend.Equation);
    }

    [Fact]
    public void Premultiplied_over_uses_one_and_one_minus_src_alpha()
    {
        var blend = GlesFormats.Blend(GpuBlendState.PremultipliedOver);
        Assert.True(blend.Enabled);
        Assert.Equal(GL_ONE, blend.SourceRgb);
        Assert.Equal(GL_ONE_MINUS_SRC_ALPHA, blend.DestinationRgb);
        Assert.Equal(GL_ONE, blend.SourceAlpha);
        Assert.Equal(GL_ONE_MINUS_SRC_ALPHA, blend.DestinationAlpha);
        Assert.Equal(GL_FUNC_ADD, blend.Equation);
    }

    [Theory]
    [InlineData(GpuSamplerFilter.Nearest, 0x2600)]
    [InlineData(GpuSamplerFilter.Linear, 0x2601)]
    public void Sampler_filters_map_to_gl_values(GpuSamplerFilter filter, uint expected)
    {
        Assert.Equal(expected, GlesFormats.SamplerFilter(filter));
    }

    [Fact]
    public void Readback_rows_are_converted_to_the_logical_byte_order()
    {
        // glReadPixels 总是给紧密 RGBA：Rgba8 原样，Bgra8 交换 R/B，R8 取红色通道
        byte[] rgba = { 1, 2, 3, 4, 5, 6, 7, 8 };

        var identity = new byte[8];
        GlesFormats.ConvertReadbackRow(rgba, identity, 2, GpuTextureFormat.Rgba8Unorm);
        Assert.Equal(rgba, identity);

        var bgra = new byte[8];
        GlesFormats.ConvertReadbackRow(rgba, bgra, 2, GpuTextureFormat.Bgra8Unorm);
        Assert.Equal(new byte[] { 3, 2, 1, 4, 7, 6, 5, 8 }, bgra);

        var r8 = new byte[2];
        GlesFormats.ConvertReadbackRow(rgba, r8, 2, GpuTextureFormat.R8Unorm);
        Assert.Equal(new byte[] { 1, 5 }, r8);
    }

    [Fact]
    public void Swap_red_blue_keeps_alpha()
    {
        byte[] source = { 10, 20, 30, 40, 50, 60, 70, 80 };
        var destination = new byte[source.Length];
        GlesFormats.SwapRedBlue(source, destination);
        Assert.Equal(new byte[] { 30, 20, 10, 40, 70, 60, 50, 80 }, destination);
        Assert.Throws<ArgumentException>(() => GlesFormats.SwapRedBlue(source, new byte[4]));
    }

    [Fact]
    public void Readback_format_check_recognizes_rgba()
    {
        Assert.True(GlesFormats.IsReadbackFormatRgba(GL_RGBA));
        Assert.False(GlesFormats.IsReadbackFormatRgba(GL_BGRA_EXT));
    }

    [Fact]
    public void Rgba16Float_format_maps_to_gl_rgba16f_half_float_and_drm_fourcc()
    {
        var storage = GlesFormats.Storage(GpuTextureFormat.Rgba16Float);
        Assert.Equal((int)GL_RGBA16F, storage.InternalFormat);
        Assert.Equal(GL_RGBA, storage.Format);
        Assert.Equal(GL_HALF_FLOAT, storage.Type);
        Assert.Equal(8, storage.BytesPerPixel);
        Assert.Equal(8, GlesFormats.BytesPerPixel(GpuTextureFormat.Rgba16Float));
        Assert.Equal(GL_RGBA, GlesFormats.UploadFormat(GpuTextureFormat.Rgba16Float, supportsBgra: false));
        Assert.False(GlesFormats.RequiresBgraToRgbaSwap(GpuTextureFormat.Rgba16Float, supportsBgra: false));

        var src = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
        var dst = new byte[16];
        GlesFormats.ConvertReadbackRow(src, dst, 2, GpuTextureFormat.Rgba16Float);
        Assert.Equal(src, dst);

        Assert.Equal(GpuTextureFormat.Rgba8Unorm, GlesFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba8Unorm));
        Assert.Equal(GpuTextureFormat.Bgra8Unorm, GlesFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Bgra8Unorm));
        Assert.Equal(GpuTextureFormat.Rgba16Float, GlesFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba16Float));
        Assert.Throws<GpuInteropException>(() => GlesFormats.ToGpuTextureFormat((ExternalGpuPixelFormat)99));

        Assert.Equal(EglConstants.DRM_FORMAT_ABGR8888, GlesFormats.ToDrmFourcc(ExternalGpuPixelFormat.Rgba8Unorm));
        Assert.Equal(EglConstants.DRM_FORMAT_ARGB8888, GlesFormats.ToDrmFourcc(ExternalGpuPixelFormat.Bgra8Unorm));
        Assert.Equal(EglConstants.DRM_FORMAT_ABGR16161616F, GlesFormats.ToDrmFourcc(ExternalGpuPixelFormat.Rgba16Float));
    }

    [Fact]
    public void Every_texture_format_has_a_mapping()
    {
        foreach (GpuTextureFormat format in Enum.GetValues(typeof(GpuTextureFormat)))
        {
            var storage = GlesFormats.Storage(format);
            Assert.True(storage.InternalFormat != 0);
            Assert.True(storage.BytesPerPixel is 1 or 4 or 8);
        }
        foreach (GpuBlendState state in Enum.GetValues(typeof(GpuBlendState)))
        {
            // Max 与双源混合只在声明了对应能力的设备上使用；GLES 不声明，映射明确拒绝
            if (state is GpuBlendState.Max or GpuBlendState.LcdDualSource)
                Assert.Throws<NotSupportedException>(() => GlesFormats.Blend(state));
            else
                Assert.Equal(GL_FUNC_ADD, GlesFormats.Blend(state).Equation);
        }
        foreach (GpuSamplerFilter filter in Enum.GetValues(typeof(GpuSamplerFilter)))
            Assert.True(GlesFormats.SamplerFilter(filter) != 0);
    }
}
