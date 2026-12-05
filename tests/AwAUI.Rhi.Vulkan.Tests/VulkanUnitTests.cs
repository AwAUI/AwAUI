using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan.Tests;

/// <summary>无硬件依赖的纯单元测试：SPIR-V 魔数、C ABI 结构体布局、格式/混合/透明合成策略与回退逻辑。</summary>
public class VulkanUnitTests
{
    [Fact]
    public void Embedded_spirv_modules_have_valid_headers()
    {
        uint[][] modules =
        {
            VulkanShaders.QuadVertexSpv,
            VulkanShaders.QuadFragmentSpv,
            VulkanShaders.QuadFastFragmentSpv,
            VulkanShaders.QuadFilterFragmentSpv,
        };

        foreach (var words in modules)
        {
            Assert.True(words.Length >= 5);
            Assert.Equal(VulkanShaders.SpirvMagic, words[0]);
            uint version = words[1];
            Assert.Equal(0x00010000u, version); // SPIR-V 1.0 (Vulkan 1.0 core compatible)
            Assert.True(words[3] > 0);          // non-zero ID bound
            Assert.Equal(0u, words[4]);         // schema reserved 0
        }
    }

    [Fact]
    public unsafe void Rhi_and_platform_surface_structs_match_abi_sizes()
    {
        Assert.Equal(176, Unsafe.SizeOf<GpuQuadInstance>());
        Assert.Equal(64, Unsafe.SizeOf<GpuClipShape>());
        Assert.Equal(32, Unsafe.SizeOf<GpuQuadUniforms>());
        Assert.Equal(32u, VulkanDevice.PushConstantSize);

        // 验证六大平台表面 CreateInfo 结构体在当前架构的对齐与非零尺寸
        Assert.True(sizeof(VkSurfaceCreateInfoOHOS) >= 24);
        Assert.True(sizeof(VkAndroidSurfaceCreateInfoKHR) >= 24);
        Assert.True(sizeof(VkWin32SurfaceCreateInfoKHR) >= 32);
        Assert.True(sizeof(VkXlibSurfaceCreateInfoKHR) >= 32);
        Assert.True(sizeof(VkWaylandSurfaceCreateInfoKHR) >= 32);
        Assert.True(sizeof(VkMetalSurfaceCreateInfoEXT) >= 24);

        Assert.Equal(1000685000u, VkConstants.VK_STRUCTURE_TYPE_SURFACE_CREATE_INFO_OHOS);
        Assert.Equal(1000008000u, VkConstants.VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR);
        Assert.Equal(1000009000u, VkConstants.VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR);
        Assert.Equal(1000004000u, VkConstants.VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR);
        Assert.Equal(1000006000u, VkConstants.VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR);
        Assert.Equal(1000217000u, VkConstants.VK_STRUCTURE_TYPE_METAL_SURFACE_CREATE_INFO_EXT);
    }

    [Fact]
    public void Format_and_blend_and_clear_color_mappings_are_consistent()
    {
        Assert.Equal(VkConstants.VK_FORMAT_R8G8B8A8_UNORM, VulkanFormats.ToVkFormat(GpuTextureFormat.Rgba8Unorm));
        Assert.Equal(VkConstants.VK_FORMAT_B8G8R8A8_UNORM, VulkanFormats.ToVkFormat(GpuTextureFormat.Bgra8Unorm));
        Assert.Equal(VkConstants.VK_FORMAT_R8_UNORM, VulkanFormats.ToVkFormat(GpuTextureFormat.R8Unorm));

        Assert.True(VulkanFormats.TryFromVkFormat(VkConstants.VK_FORMAT_B8G8R8A8_UNORM, out var bgra));
        Assert.Equal(GpuTextureFormat.Bgra8Unorm, bgra);
        Assert.False(VulkanFormats.TryFromVkFormat(9999u, out _));

        var replace = VulkanFormats.ToBlendAttachment(GpuBlendState.Replace);
        Assert.Equal(VkConstants.VK_FALSE, replace.blendEnable);

        var over = VulkanFormats.ToBlendAttachment(GpuBlendState.PremultipliedOver);
        Assert.Equal(VkConstants.VK_TRUE, over.blendEnable);
        Assert.Equal(VkConstants.VK_BLEND_FACTOR_ONE, over.srcColorBlendFactor);
        Assert.Equal(VkConstants.VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA, over.dstColorBlendFactor);
        Assert.Equal(VkConstants.VK_BLEND_FACTOR_ONE, over.srcAlphaBlendFactor);
        Assert.Equal(VkConstants.VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA, over.dstAlphaBlendFactor);

        unsafe
        {
            var clear = VulkanFormats.ToPremultipliedClearColor(new Color(1f, 0.5f, 0f, 0.5f));
            Assert.Equal(0.5f, clear.float32[0], 3);
            Assert.Equal(0.25f, clear.float32[1], 3);
            Assert.Equal(0f, clear.float32[2], 3);
            Assert.Equal(0.5f, clear.float32[3], 3);
        }
    }

    [Fact]
    public void Swapchain_composite_alpha_prefers_premultiplied_for_transparent_windows()
    {
        uint all = VkConstants.VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR
            | VkConstants.VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR
            | VkConstants.VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR;
        Assert.Equal(VkConstants.VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR, VulkanSwapchain.SelectCompositeAlpha(all));

        uint inheritAndOpaque = VkConstants.VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR | VkConstants.VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR;
        Assert.Equal(VkConstants.VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR, VulkanSwapchain.SelectCompositeAlpha(inheritAndOpaque));

        Assert.Equal(VkConstants.VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, VulkanSwapchain.SelectCompositeAlpha(VkConstants.VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR));
    }

    [Fact]
    public void Renderer_respects_software_preference_and_env_parsing()
    {
        Assert.True(VulkanRenderer.SoftwareForced("software"));
        Assert.True(VulkanRenderer.SoftwareForced("  SOFTWARE  "));
        Assert.False(VulkanRenderer.SoftwareForced("vulkan"));
        Assert.False(VulkanRenderer.SoftwareForced(null));

        using var sw1 = VulkanRenderer.Create(preferGpu: false);
        Assert.IsType<SoftwareRenderBackend>(sw1);

        using var sw2 = VulkanRenderer.CreateDeferred(preferGpu: false);
        Assert.IsType<SoftwareRenderBackend>(sw2);
    }

    [Fact]
    public void Deferred_backend_falls_back_to_software_for_unsupported_surface()
    {
        using var backend = new VulkanRenderBackend();
        string? degradedMsg = null;
        backend.Degraded += msg => degradedMsg = msg;

        var surface = new FakeFramebufferOnlySurface(new PixelSize(32, 32));
        using var target = backend.CreateRenderTarget(surface);

        Assert.True(backend.IsSoftwareFallback);
        Assert.Equal(VulkanRenderBackend.InitializationFailedCode, backend.FallbackCode);
        Assert.NotNull(degradedMsg);
        Assert.Contains(VulkanRenderBackend.InitializationFailedCode, degradedMsg);

        var dc = new DrawingContext();
        dc.FillRect(new Rect(0, 0, 16, 16), new SolidColorBrush(new Color(1, 0, 0, 1)));
        target.Render(dc.Finish(), new RenderOptions(Color.White));
    }

    sealed class FakeFramebufferOnlySurface : NativeSurface, IFramebufferSurface
    {
        readonly PixelSize _size;
        readonly byte[] _pixels;
        public FakeFramebufferOnlySurface(PixelSize size)
        {
            _size = size;
            _pixels = new byte[size.Width * size.Height * 4];
        }
        public override PixelSize Size => _size;
        public override double Scale => 1;
        public ILockedFramebuffer Lock() => new Locked(_pixels, _size);

        sealed class Locked : ILockedFramebuffer
        {
            readonly GCHandle _pin;
            public Locked(byte[] pixels, PixelSize size)
            {
                _pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                Size = size;
                RowBytes = size.Width * 4;
            }
            public IntPtr Address => _pin.AddrOfPinnedObject();
            public PixelSize Size { get; }
            public int RowBytes { get; }
            public PixelFormat Format => PixelFormat.Rgba8888;
            public void Dispose() { if (_pin.IsAllocated) _pin.Free(); }
        }
    }
}
