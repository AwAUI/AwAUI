using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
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
            VulkanShaders.PerspectiveQuadVertexSpv,
            VulkanShaders.PerspectiveQuadFragmentSpv,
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
        Assert.Equal(128, Unsafe.SizeOf<GpuPerspectiveQuadInstance>());
        Assert.Equal(128, GpuPerspectiveQuadInstance.SizeInBytes);
        Assert.Equal(64, Unsafe.SizeOf<GpuClipShape>());
        Assert.Equal(32, Unsafe.SizeOf<GpuQuadUniforms>());
        Assert.Equal(32u, VulkanDevice.PushConstantSize);
        Assert.Equal(512u, QuadPaint.Unpremultiplied);

        // 验证 GpuPerspectiveQuadInstance 精确字段偏移（8 × 16 字节对齐，与 perspective_quad.vert/frag std430 对齐）
        Assert.Equal(0, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V0)));
        Assert.Equal(16, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V1)));
        Assert.Equal(32, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V2)));
        Assert.Equal(48, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.V3)));
        Assert.Equal(64, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.VCoord)));
        Assert.Equal(80, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.TexClamp)));
        Assert.Equal(96, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.Clip)));
        Assert.Equal(112, (int)Marshal.OffsetOf<GpuPerspectiveQuadInstance>(nameof(GpuPerspectiveQuadInstance.Params)));

        // 验证外部内存与物理设备 ID 结构体常数与布局
        Assert.Equal(1000059001u, VkConstants.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2);
        Assert.Equal(1000071004u, VkConstants.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES);
        Assert.Equal(1000072001u, VkConstants.VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO);
        Assert.Equal(1000073000u, VkConstants.VK_STRUCTURE_TYPE_IMPORT_MEMORY_WIN32_HANDLE_INFO_KHR);
        Assert.Equal(1000074000u, VkConstants.VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR);
        Assert.Equal(1000127001u, VkConstants.VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO);
        Assert.Equal(1000129003u, VkConstants.VK_STRUCTURE_TYPE_IMPORT_ANDROID_HARDWARE_BUFFER_INFO_ANDROID);
        Assert.True(sizeof(VkExternalMemoryImageCreateInfo) >= 24);
        Assert.True(sizeof(VkImportMemoryFdInfoKHR) >= 24);
        Assert.True(sizeof(VkImportMemoryWin32HandleInfoKHR) >= 32);
        Assert.True(sizeof(VkImportAndroidHardwareBufferInfoANDROID) >= 24);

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
        Assert.Equal(97u, VkConstants.VK_FORMAT_R16G16B16A16_SFLOAT);
        Assert.Equal(VkConstants.VK_FORMAT_R16G16B16A16_SFLOAT, VulkanFormats.ToVkFormat(GpuTextureFormat.Rgba16Float));

        Assert.True(VulkanFormats.TryFromVkFormat(VkConstants.VK_FORMAT_B8G8R8A8_UNORM, out var bgra));
        Assert.Equal(GpuTextureFormat.Bgra8Unorm, bgra);
        Assert.True(VulkanFormats.TryFromVkFormat(VkConstants.VK_FORMAT_R16G16B16A16_SFLOAT, out var f16));
        Assert.Equal(GpuTextureFormat.Rgba16Float, f16);
        Assert.False(VulkanFormats.TryFromVkFormat(9999u, out _));

        Assert.Equal(GpuTextureFormat.Rgba8Unorm, VulkanFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba8Unorm));
        Assert.Equal(GpuTextureFormat.Bgra8Unorm, VulkanFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Bgra8Unorm));
        Assert.Equal(GpuTextureFormat.Rgba16Float, VulkanFormats.ToGpuTextureFormat(ExternalGpuPixelFormat.Rgba16Float));
        Assert.Throws<GpuInteropException>(() => VulkanFormats.ToGpuTextureFormat((ExternalGpuPixelFormat)99));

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

    [Theory]
    // Android：max(3, min)，再按 max 截断；max=0 表示无上限。
    [InlineData(true, 1, 0, 3)]
    [InlineData(true, 2, 0, 3)]
    [InlineData(true, 3, 0, 3)]
    [InlineData(true, 4, 0, 4)]
    [InlineData(true, 4, 64, 4)]
    [InlineData(true, 5, 5, 5)]
    [InlineData(true, 1, 1, 1)]
    [InlineData(true, 2, 2, 2)]
    [InlineData(true, 2, 3, 3)]
    // 其他平台：min + 1，再按 max 截断。
    [InlineData(false, 1, 0, 2)]
    [InlineData(false, 2, 0, 3)]
    [InlineData(false, 3, 0, 4)]
    [InlineData(false, 4, 0, 5)]
    [InlineData(false, 3, 3, 3)]
    [InlineData(false, 2, 8, 3)]
    [InlineData(false, 1, 1, 1)]
    public void Swapchain_image_count_follows_platform_policy_and_surface_limits(bool android, int min, int max, int expected)
    {
        var caps = new VkSurfaceCapabilitiesKHR { minImageCount = (uint)min, maxImageCount = (uint)max };
        Assert.Equal((uint)expected, VulkanSwapchain.SelectImageCount(caps, android));
    }

    [Fact]
    public void Diagnostics_report_adapter_versions_and_swapchain_layout()
    {
        uint driver = VkConstants.MakeApiVersion(0, 512, 800, 80);
        string device = VulkanDiagnostics.DescribeDevice("Adreno", 0x5143, 1, driver, VkConstants.MakeApiVersion(0, 1, 3, 284));
        Assert.Contains("adapter=\"Adreno\"", device);
        Assert.Contains("vendor=0x5143", device);
        Assert.Contains($"(0x{driver:X8})", device);
        Assert.Contains("api=1.3.284", device);

        string swapchain = VulkanDiagnostics.DescribeSwapchain(4, 4, 4, 64, 1440, 3168,
            VkConstants.VK_FORMAT_R8G8B8A8_UNORM, VkConstants.VK_PRESENT_MODE_FIFO_KHR, directRender: true);
        Assert.Equal("Vulkan swapchain: images=4 requested=4 min=4 max=64 size=1440x3168 " +
            "format=R8G8B8A8_UNORM present=FIFO path=direct", swapchain);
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
    public void Interop_info_and_external_texture_validation_enforce_contract()
    {
        var uuid = new byte[16];
        for (int i = 0; i < 16; i++) uuid[i] = (byte)(i + 1);
        var luid = new byte[8] { 1, 2, 3, 4, 5, 6, 7, 8 };

        var info = VulkanDevice.BuildInteropInfo(
            nativeDeviceHandle: (IntPtr)0x1234,
            hasExternalMemoryFd: true,
            hasExternalMemoryDmaBuf: true,
            hasExternalMemoryWin32: true,
            hasExternalMemoryAhb: true,
            hasExternalSemaphore: true,
            deviceUuid: uuid,
            adapterLuid: luid);

        Assert.Equal((nint)0x1234, info.NativeDeviceHandle);
        Assert.Equal(uuid, info.DeviceUuid.ToArray());
        Assert.Equal(luid, info.AdapterLuid.ToArray());
        Assert.Contains(ExternalGpuHandleKind.VulkanOpaqueFd, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuHandleKind.DmaBufFd, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuHandleKind.DxgiNtHandle, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuHandleKind.HardwareBuffer, info.SupportedHandleKinds);
        Assert.Contains(ExternalGpuSyncKind.ExternalSemaphore, info.SupportedSyncKinds);
        Assert.Contains(ExternalGpuSyncKind.ImplicitSameQueue, info.SupportedSyncKinds);

        // 合法描述不应抛出校验异常
        VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.VulkanOpaqueFd,
            Handle = 5,
            Width = 64,
            Height = 64,
            Format = ExternalGpuPixelFormat.Rgba8Unorm,
            MemorySize = 64 * 64 * 4,
        }, maxTextureSize: 4096);

        VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
            Handle = (nint)0x42,
            Width = 128,
            Height = 128,
            Format = ExternalGpuPixelFormat.Rgba16Float,
        }, maxTextureSize: 4096);

        // 参数非法或不支持的句柄类型必须抛出 GpuInteropException
        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.None,
            Handle = 5,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.VulkanOpaqueFd,
            Handle = 0,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = -1,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DxgiNtHandle,
            Handle = 0,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.IOSurface,
            Handle = (nint)0x100,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.WebCanvasHandle,
            Handle = 1,
            Width = 16,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 4,
            Width = 0,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.DmaBufFd,
            Handle = 4,
            Width = 8192,
            Height = 16,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.VulkanOpaqueFd,
            Handle = 4,
            Width = 16,
            Height = 16,
            MemoryOffset = -1,
        }, 4096));

        Assert.Throws<GpuInteropException>(() => VulkanDevice.ValidateExternalTextureDesc(new ExternalGpuTextureDesc
        {
            HandleKind = ExternalGpuHandleKind.VulkanOpaqueFd,
            Handle = 4,
            Width = 16,
            Height = 16,
            MemorySize = -4,
        }, 4096));
    }

    [Fact]
    public void Suboptimal_only_skips_recreation_when_the_Android_compositor_rotates()
    {
        const uint identity = VkConstants.VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR;
        const uint rotate90 = 0x00000002;
        const uint rotate270 = 0x00000008;
        Assert.False(VulkanSwapchain.ShouldRecreateOnSuboptimal(true, identity, rotate90));
        Assert.False(VulkanSwapchain.ShouldRecreateOnSuboptimal(true, identity, rotate270));
        Assert.True(VulkanSwapchain.ShouldRecreateOnSuboptimal(true, identity, identity));
        Assert.True(VulkanSwapchain.ShouldRecreateOnSuboptimal(true, rotate90, rotate90));
        Assert.True(VulkanSwapchain.ShouldRecreateOnSuboptimal(false, identity, rotate90));
    }

    [Fact]
    public void Android_rotation_uses_the_new_surface_size_when_current_extent_lags()
    {
        var caps = new VkSurfaceCapabilitiesKHR
        {
            currentExtent = new VkExtent2D { width = 720, height = 1280 },
            minImageExtent = new VkExtent2D { width = 1, height = 1 },
            maxImageExtent = new VkExtent2D { width = 4096, height = 4096 },
        };
        var landscape = new PixelSize(1280, 720);
        var extent = VulkanSwapchain.SelectImageExtent(caps, landscape, android: true);
        Assert.Equal(1280u, extent.width);
        Assert.Equal(720u, extent.height);

        // 固定尺寸的桌面表面仍以驱动报告的尺寸为准。
        Assert.Equal(caps.currentExtent, VulkanSwapchain.SelectImageExtent(caps, landscape, android: false));
        caps.currentExtent = default;
        Assert.Equal(default(VkExtent2D), VulkanSwapchain.SelectImageExtent(caps, landscape, android: true));
    }

    [Theory]
    [InlineData(0, 720)]
    [InlineData(1280, 0)]
    [InlineData(-1, 720)]
    [InlineData(1280, -1)]
    public void Empty_window_size_does_not_get_clamped_to_a_drawable_extent(int width, int height)
    {
        var size = new PixelSize(width, height);
        var caps = new VkSurfaceCapabilitiesKHR
        {
            currentExtent = new VkExtent2D { width = 720, height = 1280 },
            minImageExtent = new VkExtent2D { width = 1, height = 1 },
            maxImageExtent = new VkExtent2D { width = 4096, height = 4096 },
        };
        Assert.Equal(default(VkExtent2D), VulkanSwapchain.SelectImageExtent(caps, size, android: true));
        Assert.Equal(caps.currentExtent, VulkanSwapchain.SelectImageExtent(caps, size, android: false));

        caps.currentExtent = new VkExtent2D { width = uint.MaxValue, height = uint.MaxValue };
        Assert.Equal(default(VkExtent2D), VulkanSwapchain.SelectImageExtent(caps, size, android: false));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Variable_swapchain_extent_stays_within_device_limits(bool android)
    {
        var caps = new VkSurfaceCapabilitiesKHR
        {
            currentExtent = new VkExtent2D { width = uint.MaxValue, height = uint.MaxValue },
            minImageExtent = new VkExtent2D { width = 16, height = 16 },
            maxImageExtent = new VkExtent2D { width = 2048, height = 2048 },
        };
        var extent = VulkanSwapchain.SelectImageExtent(caps, new PixelSize(8, 2560), android);
        Assert.Equal(16u, extent.width);
        Assert.Equal(2048u, extent.height);
    }

    [Fact]
    public void Wayland_frame_pacing_prefers_mailbox_but_never_tears_with_vsync()
    {
        const uint fifo = VkConstants.VK_PRESENT_MODE_FIFO_KHR;
        const uint mailbox = VkConstants.VK_PRESENT_MODE_MAILBOX_KHR;
        const uint immediate = VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR;
        Assert.Equal(mailbox, VulkanSwapchain.SelectPresentMode([fifo, immediate, mailbox], 1, wayland: true));
        Assert.Equal(fifo, VulkanSwapchain.SelectPresentMode([fifo, immediate], 1, wayland: true));
        Assert.Equal(fifo, VulkanSwapchain.SelectPresentMode([mailbox, fifo], 1, wayland: false));
        Assert.Equal(immediate, VulkanSwapchain.SelectPresentMode([fifo, immediate], 0, wayland: false));
        Assert.Equal(mailbox, VulkanSwapchain.SelectPresentMode([immediate, mailbox], 0, wayland: true));
        Assert.Equal(fifo, VulkanSwapchain.SelectPresentMode([], 0, wayland: true));
    }

    [Fact]
    public void Deferred_backend_falls_back_to_software_for_unsupported_surface()
    {
        using var backend = new VulkanRenderBackend();
        bool created = false;
        backend.DeviceCreated += _ => created = true;
        string? degradedMsg = null;
        backend.Degraded += msg => degradedMsg = msg;

        var surface = new FakeFramebufferOnlySurface(new PixelSize(32, 32));
        using var target = backend.CreateRenderTarget(surface);

        Assert.True(backend.IsSoftwareFallback);
        Assert.False(created);
        Assert.Null(backend.Device);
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
