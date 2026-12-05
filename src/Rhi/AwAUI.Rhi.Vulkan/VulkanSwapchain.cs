using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// Vulkan WSI 交换链（<c>VK_KHR_swapchain</c>）：
/// <list type="bullet">
/// <item>支持六大原生窗口表面：HarmonyOS (<c>VK_OHOS_surface</c>)、Android (<c>VK_KHR_android_surface</c>)、
/// Win32 (<c>VK_KHR_win32_surface</c>)、X11 (<c>VK_KHR_xlib_surface</c>)、Wayland (<c>VK_KHR_wayland_surface</c>)、
/// macOS/MoltenVK (<c>VK_EXT_metal_surface</c>)。</item>
/// <item>支持延迟绑定与热重建：移动平台（HarmonyOS / Android）原生窗口句柄初始为 0 或前后台切换变化时，
/// 在 <see cref="AcquireNextTexture"/> 自动延迟创建或重建 <c>VkSurfaceKHR</c> 与 <c>VkSwapchainKHR</c>。</item>
/// <item>优先选择 <c>VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR</c> 以原生支持透明/毛玻璃窗口合成。</item>
/// <item>支持诊断钩子 <see cref="CapturePresentedFrames"/> 与 <see cref="ReadPresentedFrame"/>。</item>
/// </list>
/// </summary>
public sealed unsafe class VulkanSwapchain : GpuSwapchain
{
    readonly VulkanDevice _device;
    readonly NativeSurface _surface;
    readonly ulong[] _imageAvailableSemaphores;
    ulong[] _renderFinishedSemaphores = Array.Empty<ulong>();

    IntPtr _boundNativeWindow;
    ulong _vkSurface;
    ulong _swapchain;
    uint _vkFormat = VkConstants.VK_FORMAT_B8G8R8A8_UNORM;
    GpuTextureFormat _format = GpuTextureFormat.Bgra8Unorm;
    PixelSize _requestedSize;
    PixelSize _extent;
    VulkanTexture[] _images = Array.Empty<VulkanTexture>();
    VulkanTexture? _stagingRenderTarget;
    bool _directRender = true;
    bool _canReadSwapchainImage = true;

    int _syncIndex;
    int _acquiredImageIndex = -1;
    int _acquiredSyncIndex = -1;
    bool _needsRecreate;
    int _swapInterval = 1;
    int _appliedSwapInterval = 1;

    // 诊断帧捕获
    bool _capturePresentedFrames;
    VulkanReadback? _lastCapturedReadback;
    PixelSize _lastCapturedSize;
    GpuTextureFormat _lastCapturedFormat;

    VulkanSwapchain(VulkanDevice device, NativeSurface surface, IntPtr boundNativeWindow, ulong vkSurface, PixelSize size)
    {
        _device = device;
        _surface = surface;
        _boundNativeWindow = boundNativeWindow;
        _vkSurface = vkSurface;
        _requestedSize = size;

        _imageAvailableSemaphores = new ulong[VulkanDevice.MaxFramesInFlight];
        for (int i = 0; i < VulkanDevice.MaxFramesInFlight; i++)
            _imageAvailableSemaphores[i] = CreateSemaphore(device);

        if (_vkSurface != 0 && size.Width > 0 && size.Height > 0)
            RecreateSwapchain();
    }

    internal static VulkanSwapchain Create(VulkanDevice device, NativeSurface surface)
    {
        if (!VulkanDevice.HasSupportedSurfaceFeature(surface, out IntPtr nativeWindow))
        {
            throw new NotSupportedException(
                "The Vulkan device requires a surface that provides IOhosWindowSurface, IAndroidWindowSurface, " +
                "IWin32WindowSurface, IX11WindowSurface, IWlEglSurface or IMetalLayerSurface.");
        }

        ulong vkSurface = 0;
        if (nativeWindow != IntPtr.Zero)
            VulkanDevice.TryCreateVkSurface(device.InstanceApi, surface, out vkSurface, out nativeWindow);

        return new VulkanSwapchain(device, surface, nativeWindow, vkSurface, surface.Size);
    }

    static ulong CreateSemaphore(VulkanDevice device)
    {
        var info = new VkSemaphoreCreateInfo { sType = VkConstants.VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO };
        ulong sem = 0;
        VulkanFormats.Check(device.DeviceApi.CreateSemaphore(device.Handle, &info, null, &sem), "vkCreateSemaphore", device);
        return sem;
    }

    public override PixelSize Size => _extent.Width > 0 && _extent.Height > 0 ? _extent : _requestedSize;
    public override GpuTextureFormat Format => _format;

    /// <summary>交换链是否已绑定有效原生表面。</summary>
    public bool IsValid => _vkSurface != 0 && _swapchain != 0;

    /// <summary>垂直同步间隔：1 = FIFO（默认，跟随刷新率）；0 = 优先 Mailbox / Immediate。</summary>
    public int SwapInterval
    {
        get => _swapInterval;
        set
        {
            int clamped = value <= 0 ? 0 : 1;
            if (_swapInterval != clamped)
            {
                _swapInterval = clamped;
                _needsRecreate = true;
            }
        }
    }

    /// <summary>诊断开关：每次呈现前录制一次完整帧回读，供 <see cref="ReadPresentedFrame"/> 检验输出像素。</summary>
    internal bool CapturePresentedFrames
    {
        get => _capturePresentedFrames;
        set
        {
            _capturePresentedFrames = value;
            if (!value)
            {
                _lastCapturedReadback?.Dispose();
                _lastCapturedReadback = null;
            }
        }
    }

    internal ulong CurrentImageAvailableSemaphore => _imageAvailableSemaphores[_acquiredSyncIndex >= 0 ? _acquiredSyncIndex : _syncIndex];
    internal ulong CurrentRenderFinishedSemaphore => _renderFinishedSemaphores[_acquiredImageIndex];

    public override void Resize(PixelSize size)
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(VulkanSwapchain));
        if (size == _requestedSize) return;
        _requestedSize = size;
        _needsRecreate = true;
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(VulkanSwapchain));
        if (_device.IsLost) return null;

        if (!EnsureSurfaceBound()) return null;

        var targetSize = _requestedSize.Width > 0 && _requestedSize.Height > 0 ? _requestedSize : _surface.Size;
        if (targetSize.Width <= 0 || targetSize.Height <= 0) return null;
        if (targetSize != _requestedSize)
        {
            _requestedSize = targetSize;
            _needsRecreate = true;
        }

        if (_swapchain == 0 || _needsRecreate || _appliedSwapInterval != _swapInterval)
        {
            if (!RecreateSwapchain()) return null;
        }

        // 若上一帧 Acquire 后未调用 Present（帧被取消），轮换同步槽位避免复用仍处于已发信号状态的 Semaphore
        if (_acquiredImageIndex >= 0)
        {
            _acquiredImageIndex = -1;
            _acquiredSyncIndex = -1;
            _syncIndex = (_syncIndex + 1) % VulkanDevice.MaxFramesInFlight;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint imageIndex = 0;
            int syncSlot = _syncIndex;
            int res = _device.DeviceApi.AcquireNextImageKHR(
                _device.Handle,
                _swapchain,
                ulong.MaxValue,
                _imageAvailableSemaphores[syncSlot],
                0,
                &imageIndex);

            if (res == VkConstants.VK_SUCCESS || res == VkConstants.VK_SUBOPTIMAL_KHR)
            {
                if (res == VkConstants.VK_SUBOPTIMAL_KHR) _needsRecreate = true;
                _acquiredImageIndex = (int)imageIndex;
                _acquiredSyncIndex = syncSlot;
                return _directRender ? _images[_acquiredImageIndex] : _stagingRenderTarget;
            }
            if (res == VkConstants.VK_ERROR_OUT_OF_DATE_KHR)
            {
                if (!RecreateSwapchain()) return null;
                continue;
            }
            if (res == VkConstants.VK_ERROR_SURFACE_LOST_KHR)
            {
                DestroySurfaceAndSwapchain();
                return null;
            }
            VulkanFormats.Check(res, "vkAcquireNextImageKHR", _device);
        }
        return null;
    }

    internal bool PreparePresent(VulkanCommandList commands, out VulkanReadback? captureReadback)
    {
        captureReadback = null;
        if (_acquiredImageIndex < 0 || _acquiredImageIndex >= _images.Length || _swapchain == 0)
            return false;

        var swapImg = _images[_acquiredImageIndex];
        var sourceImg = _directRender ? swapImg : _stagingRenderTarget!;

        if (!_directRender && _stagingRenderTarget is not null)
        {
            commands.CopyTexture(
                _stagingRenderTarget,
                new PixelRect(0, 0, _extent.Width, _extent.Height),
                swapImg,
                0,
                0);
        }

        if (_capturePresentedFrames && (_canReadSwapchainImage || !_directRender))
        {
            _lastCapturedReadback?.Dispose();
            captureReadback = (VulkanReadback)commands.ReadTexture(sourceImg, new PixelRect(0, 0, _extent.Width, _extent.Height));
            _lastCapturedReadback = captureReadback;
            _lastCapturedSize = _extent;
            _lastCapturedFormat = sourceImg.Format;
        }

        commands.TransitionImage(swapImg, VkConstants.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, preserveContents: true);
        return true;
    }

    internal void SubmitPresent(VulkanSubmission submission)
    {
        if (_acquiredImageIndex < 0 || _swapchain == 0) return;
        ulong sc = _swapchain;
        uint imgIndex = (uint)_acquiredImageIndex;
        ulong waitSem = _renderFinishedSemaphores[_acquiredImageIndex];
        var presentInfo = new VkPresentInfoKHR
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_PRESENT_INFO_KHR,
            waitSemaphoreCount = 1,
            pWaitSemaphores = &waitSem,
            swapchainCount = 1,
            pSwapchains = &sc,
            pImageIndices = &imgIndex,
        };
        int res = _device.DeviceApi.QueuePresentKHR(_device.Queue, &presentInfo);
        _acquiredImageIndex = -1;
        _acquiredSyncIndex = -1;
        _syncIndex = (_syncIndex + 1) % VulkanDevice.MaxFramesInFlight;

        if (res == VkConstants.VK_ERROR_OUT_OF_DATE_KHR || res == VkConstants.VK_SUBOPTIMAL_KHR)
        {
            _needsRecreate = true;
            return;
        }
        if (res == VkConstants.VK_ERROR_SURFACE_LOST_KHR)
        {
            DestroySurfaceAndSwapchain();
            return;
        }
        VulkanFormats.Check(res, "vkQueuePresentKHR", _device);
    }

    /// <summary>读回最近一次捕获的呈现帧（RGBA8 预乘，顶行优先）；未开启捕获或尚未呈现时返回 null。</summary>
    internal Bitmap? ReadPresentedFrame()
    {
        if (_lastCapturedReadback is null || _lastCapturedSize.Width <= 0 || _lastCapturedSize.Height <= 0)
            return null;

        var bmp = new Bitmap(_lastCapturedSize);
        int byteCount = bmp.RowBytes * _lastCapturedSize.Height;
        unsafe
        {
            var dst = new Span<byte>((void*)bmp.Address, byteCount);
            _lastCapturedReadback.CopyTo(dst, bmp.RowBytes);
            if (_lastCapturedFormat == GpuTextureFormat.Bgra8Unorm)
            {
                for (int i = 0; i < byteCount; i += 4)
                {
                    byte b = dst[i];
                    dst[i] = dst[i + 2];
                    dst[i + 2] = b;
                }
            }
        }
        return bmp;
    }

    bool EnsureSurfaceBound()
    {
        if (!VulkanDevice.HasSupportedSurfaceFeature(_surface, out IntPtr currentWindow))
            return false;

        if (currentWindow == IntPtr.Zero)
        {
            if (_vkSurface != 0) DestroySurfaceAndSwapchain();
            return false;
        }

        if (_vkSurface != 0 && currentWindow == _boundNativeWindow)
            return true;

        DestroySurfaceAndSwapchain();
        if (!VulkanDevice.TryCreateVkSurface(_device.InstanceApi, _surface, out ulong newSurface, out IntPtr bound))
            return false;

        _vkSurface = newSurface;
        _boundNativeWindow = bound;
        _needsRecreate = true;
        return true;
    }

    bool RecreateSwapchain()
    {
        if (_vkSurface == 0) return false;
        var instApi = _device.InstanceApi;
        var devApi = _device.DeviceApi;

        if (instApi.GetPhysicalDeviceSurfaceCapabilitiesKHR == null
            || instApi.GetPhysicalDeviceSurfaceFormatsKHR == null
            || instApi.GetPhysicalDeviceSurfacePresentModesKHR == null)
        {
            return false;
        }

        // 确认当前设备的队列族支持呈现到此表面（多 GPU 场景保护）
        if (instApi.GetPhysicalDeviceSurfaceSupportKHR != null)
        {
            uint supported = 0;
            if (instApi.GetPhysicalDeviceSurfaceSupportKHR(_device.PhysicalDevice, _device.QueueFamilyIndex, _vkSurface, &supported) != VkConstants.VK_SUCCESS
                || supported == 0)
            {
                return false;
            }
        }

        _device.WaitIdle();
        DestroySwapchainImagesOnly();

        VkSurfaceCapabilitiesKHR caps;
        if (instApi.GetPhysicalDeviceSurfaceCapabilitiesKHR(_device.PhysicalDevice, _vkSurface, &caps) != VkConstants.VK_SUCCESS)
            return false;

        uint width = caps.currentExtent.width != uint.MaxValue
            ? caps.currentExtent.width
            : Clamp((uint)_requestedSize.Width, caps.minImageExtent.width, caps.maxImageExtent.width);
        uint height = caps.currentExtent.height != uint.MaxValue
            ? caps.currentExtent.height
            : Clamp((uint)_requestedSize.Height, caps.minImageExtent.height, caps.maxImageExtent.height);
        if (width == 0 || height == 0) return false;

        SelectSurfaceFormat(instApi, out uint vkFormat, out uint colorSpace, out GpuTextureFormat gpuFormat);
        uint presentMode = SelectPresentMode(instApi, _swapInterval);
        uint compositeAlpha = SelectCompositeAlpha(caps.supportedCompositeAlpha);

        uint imageCount = caps.minImageCount + 1;
        if (caps.maxImageCount > 0 && imageCount > caps.maxImageCount)
            imageCount = caps.maxImageCount;

        bool canTransferSrc = (caps.supportedUsageFlags & VkConstants.VK_IMAGE_USAGE_TRANSFER_SRC_BIT) != 0;
        bool canTransferDst = (caps.supportedUsageFlags & VkConstants.VK_IMAGE_USAGE_TRANSFER_DST_BIT) != 0;
        uint usage = VkConstants.VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;
        if (canTransferSrc) usage |= VkConstants.VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
        if (canTransferDst) usage |= VkConstants.VK_IMAGE_USAGE_TRANSFER_DST_BIT;

        // 移动端（HarmonyOS / Android）优先选择 IDENTITY 变换，由系统合成器负责旋转，避免着色器未做预旋转导致画面横置
        uint preTransform = (caps.supportedTransforms & VkConstants.VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR) != 0
            ? VkConstants.VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR
            : (caps.currentTransform != 0 ? caps.currentTransform : VkConstants.VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR);

        ulong oldSwapchain = _swapchain;
        var createInfo = new VkSwapchainCreateInfoKHR
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
            surface = _vkSurface,
            minImageCount = imageCount,
            imageFormat = vkFormat,
            imageColorSpace = colorSpace,
            imageExtent = new VkExtent2D { width = width, height = height },
            imageArrayLayers = 1,
            imageUsage = usage,
            imageSharingMode = VkConstants.VK_SHARING_MODE_EXCLUSIVE,
            preTransform = preTransform,
            compositeAlpha = compositeAlpha,
            presentMode = presentMode,
            clipped = VkConstants.VK_TRUE,
            oldSwapchain = oldSwapchain,
        };

        ulong newSwapchain = 0;
        int res = devApi.CreateSwapchainKHR(_device.Handle, &createInfo, null, &newSwapchain);
        if (oldSwapchain != 0)
            devApi.DestroySwapchainKHR(_device.Handle, oldSwapchain, null);
        _swapchain = 0;

        if (res != VkConstants.VK_SUCCESS || newSwapchain == 0)
            return false;

        _swapchain = newSwapchain;
        _vkFormat = vkFormat;
        _format = gpuFormat;
        _extent = new PixelSize((int)width, (int)height);
        _appliedSwapInterval = _swapInterval;
        _needsRecreate = false;

        uint scCount = 0;
        VulkanFormats.Check(devApi.GetSwapchainImagesKHR(_device.Handle, _swapchain, &scCount, null), "vkGetSwapchainImagesKHR(count)", _device);
        var rawImages = new ulong[scCount];
        fixed (ulong* pImgs = rawImages)
            VulkanFormats.Check(devApi.GetSwapchainImagesKHR(_device.Handle, _swapchain, &scCount, pImgs), "vkGetSwapchainImagesKHR", _device);

        var texDesc = new GpuTextureDesc((int)width, (int)height, gpuFormat, GpuTextureUsage.RenderTarget);
        _images = new VulkanTexture[scCount];
        _renderFinishedSemaphores = new ulong[scCount];
        for (int i = 0; i < scCount; i++)
        {
            ulong view = _device.CreateImageView(rawImages[i], vkFormat);
            _images[i] = new VulkanTexture(_device, texDesc, rawImages[i], 0, view, ownsImage: false, VkConstants.VK_IMAGE_LAYOUT_UNDEFINED);
            // 按交换链图像索引独立分配 renderFinishedSemaphore，严格避免呈现引擎尚未释放信号量即被复用（Vulkan 规范要求）
            _renderFinishedSemaphores[i] = CreateSemaphore(_device);
        }

        // 若驱动不支持从交换链直接 TRANSFER_SRC（DstCopy / Capture 需要），且支持 TRANSFER_DST，则渲染到离屏目标再 Copy
        _canReadSwapchainImage = canTransferSrc;
        _directRender = canTransferSrc || !canTransferDst;
        if (!_directRender)
        {
            _stagingRenderTarget = (VulkanTexture)_device.CreateTexture(
                new GpuTextureDesc((int)width, (int)height, gpuFormat, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        }
        return true;
    }

    void SelectSurfaceFormat(VulkanInstanceApi instApi, out uint vkFormat, out uint colorSpace, out GpuTextureFormat gpuFormat)
    {
        vkFormat = VkConstants.VK_FORMAT_B8G8R8A8_UNORM;
        colorSpace = VkConstants.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR;
        gpuFormat = GpuTextureFormat.Bgra8Unorm;

        uint count = 0;
        if (instApi.GetPhysicalDeviceSurfaceFormatsKHR(_device.PhysicalDevice, _vkSurface, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return;

        var formats = new VkSurfaceFormatKHR[count];
        fixed (VkSurfaceFormatKHR* pFormats = formats)
        {
            if (instApi.GetPhysicalDeviceSurfaceFormatsKHR(_device.PhysicalDevice, _vkSurface, &count, pFormats) != VkConstants.VK_SUCCESS)
                return;
        }

        // 优先选择 BGRA8_UNORM / RGBA8_UNORM（非 sRGB，与 AwAUI 预乘管线一致）
        for (int i = 0; i < formats.Length; i++)
        {
            if (formats[i].format == VkConstants.VK_FORMAT_R8G8B8A8_UNORM && formats[i].colorSpace == VkConstants.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR)
            {
                vkFormat = formats[i].format;
                colorSpace = formats[i].colorSpace;
                gpuFormat = GpuTextureFormat.Rgba8Unorm;
                return;
            }
        }
        for (int i = 0; i < formats.Length; i++)
        {
            if (formats[i].format == VkConstants.VK_FORMAT_B8G8R8A8_UNORM && formats[i].colorSpace == VkConstants.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR)
            {
                vkFormat = formats[i].format;
                colorSpace = formats[i].colorSpace;
                gpuFormat = GpuTextureFormat.Bgra8Unorm;
                return;
            }
        }
        for (int i = 0; i < formats.Length; i++)
        {
            if (VulkanFormats.TryFromVkFormat(formats[i].format, out var mapped) && mapped != GpuTextureFormat.R8Unorm)
            {
                vkFormat = formats[i].format;
                colorSpace = formats[i].colorSpace;
                gpuFormat = mapped;
                return;
            }
        }
    }

    uint SelectPresentMode(VulkanInstanceApi instApi, int swapInterval)
    {
        if (swapInterval >= 1) return VkConstants.VK_PRESENT_MODE_FIFO_KHR;

        uint count = 0;
        if (instApi.GetPhysicalDeviceSurfacePresentModesKHR(_device.PhysicalDevice, _vkSurface, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return VkConstants.VK_PRESENT_MODE_FIFO_KHR;

        var modes = new uint[count];
        fixed (uint* pModes = modes)
        {
            if (instApi.GetPhysicalDeviceSurfacePresentModesKHR(_device.PhysicalDevice, _vkSurface, &count, pModes) != VkConstants.VK_SUCCESS)
                return VkConstants.VK_PRESENT_MODE_FIFO_KHR;
        }

        bool hasImmediate = false;
        for (int i = 0; i < modes.Length; i++)
        {
            if (modes[i] == VkConstants.VK_PRESENT_MODE_MAILBOX_KHR) return VkConstants.VK_PRESENT_MODE_MAILBOX_KHR;
            if (modes[i] == VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR) hasImmediate = true;
        }
        return hasImmediate ? VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR : VkConstants.VK_PRESENT_MODE_FIFO_KHR;
    }

    internal static uint SelectCompositeAlpha(uint supportedFlags)
    {
        if ((supportedFlags & VkConstants.VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR) != 0)
            return VkConstants.VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR;
        if ((supportedFlags & VkConstants.VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR) != 0)
            return VkConstants.VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR;
        if ((supportedFlags & VkConstants.VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR) != 0)
            return VkConstants.VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR;
        return VkConstants.VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR;
    }

    static uint Clamp(uint v, uint min, uint max) => v < min ? min : (v > max ? max : v);

    void DestroySwapchainImagesOnly()
    {
        _stagingRenderTarget?.Dispose();
        _stagingRenderTarget = null;
        for (int i = 0; i < _images.Length; i++)
            _images[i]?.Dispose();
        _images = Array.Empty<VulkanTexture>();
        if (!_device.IsDisposed)
        {
            for (int i = 0; i < _renderFinishedSemaphores.Length; i++)
                if (_renderFinishedSemaphores[i] != 0) _device.DeviceApi.DestroySemaphore(_device.Handle, _renderFinishedSemaphores[i], null);
        }
        _renderFinishedSemaphores = Array.Empty<ulong>();
        _acquiredImageIndex = -1;
        _acquiredSyncIndex = -1;
    }

    void DestroySurfaceAndSwapchain()
    {
        if (!_device.IsDisposed && !_device.IsLost)
            _device.WaitIdle();
        DestroySwapchainImagesOnly();
        if (_swapchain != 0 && !_device.IsDisposed && _device.DeviceApi.DestroySwapchainKHR != null)
        {
            _device.DeviceApi.DestroySwapchainKHR(_device.Handle, _swapchain, null);
            _swapchain = 0;
        }
        if (_vkSurface != 0 && !_device.IsDisposed && _device.InstanceApi.DestroySurfaceKHR != null)
        {
            _device.InstanceApi.DestroySurfaceKHR(_device.InstanceApi.Instance, _vkSurface, null);
            _vkSurface = 0;
        }
        _boundNativeWindow = IntPtr.Zero;
    }

    protected override void Release()
    {
        _lastCapturedReadback?.Dispose();
        _lastCapturedReadback = null;

        DestroySurfaceAndSwapchain();

        if (!_device.IsDisposed)
        {
            for (int i = 0; i < _imageAvailableSemaphores.Length; i++)
                if (_imageAvailableSemaphores[i] != 0) _device.DeviceApi.DestroySemaphore(_device.Handle, _imageAvailableSemaphores[i], null);
        }
    }
}
