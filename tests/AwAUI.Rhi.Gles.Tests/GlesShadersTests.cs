using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;

namespace AwAUI.Rhi.Gles.Tests;

/// <summary>
/// GLSL ES 3.00 源码的完整性：每个 <see cref="GpuPipelineKind"/> 都有可编译形态的顶点 / 片元源码，
/// 与 Metal 版算法一一对应，并且不含 Metal 专有语法。
/// </summary>
public class GlesShadersTests
{
    static readonly string[] RequiredFragmentFunctions =
    {
        "rectCoverage", "halfPlaneCoverage", "cornerRadius", "roundRectCoverage", "applyAliasing",
        "erfApprox", "gaussCdf", "normInv", "roundRectSpan", "blurBand", "blurredRoundRect", "shadowShape",
        "applySpread", "twoPointConical", "gradientColor", "imageColor",
        "hardLight", "softLight", "blendChannel", "blendModes", "filterRead", "filterPass",
    };

    [Theory]
    [InlineData(GpuPipelineKind.Quad)]
    [InlineData(GpuPipelineKind.QuadFast)]
    [InlineData(GpuPipelineKind.QuadSolid)]
    [InlineData(GpuPipelineKind.PerspectiveQuad)]
    public void Every_pipeline_kind_has_versioned_shaders(GpuPipelineKind kind)
    {
        Assert.True(GlesShaders.TryGet(kind, out var vertex, out var fragment));
        Assert.StartsWith("#version 300 es", vertex);
        Assert.StartsWith("#version 300 es", fragment);
        Assert.Contains("void main", vertex);
        Assert.Contains("void main", fragment);
        Assert.Contains("gl_Position", vertex);
        Assert.Contains("gl_FragCoord", fragment);
        Assert.Contains("fragColor", fragment);
    }

    [Fact]
    public void Every_declared_pipeline_kind_is_listed_and_resolvable()
    {
        Assert.NotEmpty(GlesShaders.PipelineKinds);
        Assert.Contains(GpuPipelineKind.Quad, GlesShaders.PipelineKinds);
        foreach (GpuPipelineKind kind in GlesShaders.PipelineKinds)
        {
            Assert.True(GlesShaders.TryGet(kind, out _, out _), $"{kind} has no shaders.");
        }
        foreach (GpuPipelineKind kind in Enum.GetValues(typeof(GpuPipelineKind)))
        {
            bool listed = Array.IndexOf(GlesShaders.PipelineKinds, kind) >= 0;
            Assert.Equal(listed, GlesShaders.TryGet(kind, out _, out _));
        }
        Assert.False(GlesShaders.TryGet((GpuPipelineKind)200, out _, out _));
    }

    [Fact]
    public void Fragment_shader_uses_gaussian_recurrence_and_6_point_quadrature()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out _, out var fragment));
        // 高斯模糊使用递推，不再在循环内逐 tap 调用 exp(-float(t * t) * inv)
        Assert.Contains("exp(-2.0 * inv)", fragment);
        Assert.DoesNotContain("exp(-float(t * t) * inv)", fragment);
        // 圆角矩形解析阴影使用 6 点 Gauss-Legendre 求积（含 normInv）
        Assert.Contains("0.9324695142", fragment);
        Assert.Contains("0.1713244924", fragment);
        Assert.Contains("normInv(", fragment);
    }

    [Fact]
    public void Quad_fragment_contains_all_algorithm_steps()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out _, out var fragment));
        foreach (var name in RequiredFragmentFunctions)
            Assert.Contains(name, fragment);

        // 纹理读取、裁剪形状数组与混合模式必须有对应实现
        Assert.Contains("texelFetch", fragment);
        Assert.Contains("textureSize", fragment);
        Assert.Contains("clipShapesTex", fragment);
        Assert.Contains("dstTex", fragment);
        Assert.Contains("coverageTex", fragment);
        Assert.Contains("lutTex", fragment);
        Assert.Contains("clipTex", fragment);
        Assert.Contains("layout(std140) uniform QuadUniforms", fragment);
        Assert.Contains("switch (mode)", fragment);
        // QuadPaint.Unpremultiplied (512u)
        Assert.Contains("512u", fragment);
        Assert.Contains("c.rgb *= c.a;", fragment);
    }

    [Fact]
    public void Perspective_quad_shaders_and_layout_match_rhi_contract()
    {
        Assert.Contains(GpuPipelineKind.PerspectiveQuad, GlesShaders.PipelineKinds);
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.PerspectiveQuad, out var vertex, out var fragment));

        Assert.Equal(128, Unsafe.SizeOf<GpuPerspectiveQuadInstance>());
        Assert.Equal(GpuPerspectiveQuadInstance.SizeInBytes, GlesShaders.PerspectiveInstanceStride);
        Assert.Equal(8, GlesShaders.PerspectiveInstanceAttributeCount);
        Assert.Equal(8 * 16, GlesShaders.PerspectiveInstanceStride);

        Assert.Equal(0, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V0)));
        Assert.Equal(16, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V1)));
        Assert.Equal(32, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V2)));
        Assert.Equal(48, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V3)));
        Assert.Equal(64, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.VCoord)));
        Assert.Equal(80, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.TexClamp)));
        Assert.Equal(96, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.Clip)));
        Assert.Equal(112, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.Params)));

        Assert.Equal(8, Count(vertex, "layout(location ="));
        Assert.Contains("gl_VertexID", vertex);
        Assert.Contains("layout(std140) uniform QuadUniforms", vertex);
        Assert.Contains("out vec2 vUv;", vertex);
        Assert.Contains("out vec2 vEdge;", vertex);

        Assert.Contains("in vec2 vUv;", fragment);
        Assert.Contains("in vec2 vEdge;", fragment);
        Assert.Contains("fwidth(", fragment);
        Assert.Contains("texelFetch", fragment);
        Assert.Contains("roundRectCoverage", fragment);
        Assert.Contains("blendModes", fragment);
        Assert.Contains("src.rgb *= src.a;", fragment);

        foreach (var source in new[] { vertex, fragment })
        {
            Assert.DoesNotContain("texture2d<", source);
            Assert.DoesNotContain("[[position]]", source);
            Assert.DoesNotContain("[[stage_in]]", source);
            Assert.DoesNotContain("float4", source);
            Assert.DoesNotContain("#include", source);
        }
    }

    [Fact]
    public void Gles_interop_info_and_external_texture_validation_enforce_contract()
    {
        var info = GlesDevice.BuildInteropInfo((IntPtr)0x5678, supportsDmaBufImport: true, supportsHardwareBufferImport: true);
        Assert.Equal((nint)0x5678, info.NativeDeviceHandle);
        Assert.Contains(ExternalGpuHandleKind.DmaBufFd, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuHandleKind.HardwareBuffer, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuSyncKind.ImplicitSameQueue, info.SupportedSyncKinds);

        GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 7,
            Width = 64,
            Height = 64,
            Format = ExternalGpuPixelFormat.Rgba8Unorm,
            RowPitch = 256,
        }, maxTextureSize: 4096);

        GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.HardwareBuffer,
            Handle = (nint)0x2000,
            Width = 32,
            Height = 32,
            Format = ExternalGpuPixelFormat.Rgba16Float,
        }, maxTextureSize: 4096);

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.None,
            Handle = 7,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 0,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = -3,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.HardwareBuffer,
            Handle = 0,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
            Handle = (nint)1,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)1,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 7,
            Width = 0,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 7,
            Width = 4097,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 7,
            Width = 16,
            Height = 16,
            MemoryOffset = -1,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => GlesDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 7,
            Width = 16,
            Height = 16,
            RowPitch = -8,
        }, 4096));
    }

    [Fact]
    public void Vertex_shader_uses_one_attribute_per_instance_field()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out var vertex, out _));
        Assert.Equal(GlesShaders.AttributeCount, Count(vertex, "layout(location ="));
        Assert.Equal(11, GlesShaders.AttributeCount);
        Assert.Contains("layout(location = 10) in uvec4 aKinds;", vertex);
        Assert.Contains("gl_VertexID", vertex);
        Assert.Contains("flat out", vertex);
        // 10 个字段经 flat varying 传给片元着色器（bounds 只在顶点着色器使用）
        Assert.Equal(10, Count(vertex, "flat out"));
    }

    [Fact]
    public void Fragment_shader_receives_flat_varyings()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out _, out var fragment));
        Assert.Equal(10, Count(fragment, "flat in"));
        Assert.Contains("flat in uvec4 vKinds;", fragment);
        Assert.Contains("layout(location = 0) out vec4 fragColor;", fragment);
    }

    [Fact]
    public void Fragment_shaders_never_read_the_window_space_y()
    {
        // Mesa 在切换 FBO / 窗口帧缓冲后，gl_FragCoord.y 仍按上一个目标翻转（#193、#226、#227）
        foreach (GpuPipelineKind kind in GlesShaders.PipelineKinds)
        {
            Assert.True(GlesShaders.TryGet(kind, out var vertex, out var fragment));
            string varying = kind == GpuPipelineKind.PerspectiveQuad ? "float vLogicalYw;" : "float vLogicalY;";
            Assert.Contains("out " + varying, vertex);
            Assert.Contains("in " + varying, fragment);
            Assert.DoesNotMatch(@"gl_FragCoord(?!\.[xw]\b)", System.Text.RegularExpressions.Regex.Replace(fragment, "//.*", ""));
        }
    }

    [Fact]
    public void Shaders_do_not_use_metal_only_syntax()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out var vertex, out var fragment));
        foreach (var source in new[] { vertex, fragment })
        {
            Assert.DoesNotContain("texture2d<", source);
            Assert.DoesNotContain("[[position]]", source);
            Assert.DoesNotContain("[[stage_in]]", source);
            Assert.DoesNotContain("thread float", source);
            Assert.DoesNotContain("float4", source);
            Assert.DoesNotContain("half4", source);
            Assert.DoesNotContain("#include", source);
        }
        Assert.DoesNotContain("::", fragment);
    }

    [Fact]
    public void Instance_layout_matches_the_rhi_contract()
    {
        Assert.Equal(GpuQuadInstance.SizeInBytes, GlesShaders.InstanceStride);
        Assert.Equal(176, GlesShaders.InstanceStride);
        Assert.Equal(0, (int)QuadShape.Rect);
        Assert.Equal(7, (int)QuadShape.Filter);
        // 每个裁剪形状 64 字节 = 4 个 RGBA32F 纹素
        Assert.Equal(4, GlesShaders.ClipShapeTexels);
        Assert.Equal(GpuClipShape.SizeInBytes, GlesShaders.ClipShapeTexels * 16);
    }

    [Fact]
    public void Texture_units_cover_the_four_slots_and_clip_shapes()
    {
        Assert.Equal(5, GlesShaders.TextureUnitCount);
        Assert.Equal(0, GpuQuadUniforms.CoverageTextureSlot);
        Assert.Equal(1, GpuQuadUniforms.GradientTextureSlot);
        Assert.Equal(2, GpuQuadUniforms.ClipTextureSlot);
        Assert.Equal(3, GpuQuadUniforms.DstTextureSlot);
    }

    [Fact]
    public void Shader_sources_are_nonempty_and_have_unique_entry_points()
    {
        Assert.True(GlesShaders.TryGet(GpuPipelineKind.Quad, out var vertex, out var fragment));
        Assert.Contains("void main()", vertex);
        Assert.Contains("void main()", fragment);
        Assert.Equal(1, Count(vertex, "void main()"));
        Assert.Equal(1, Count(fragment, "void main()"));
    }

    static int Count(string source, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }
}
