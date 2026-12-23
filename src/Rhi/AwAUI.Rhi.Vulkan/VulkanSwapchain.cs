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
    readonly IOhosWindowSurface? _ohosSurface;
    readonly IAndroidWindowSurface? _androidSurface;
    readonly IWin32WindowSurface? _win32Surface;
    readonly IX11WindowSurface? _x11Surface;
    readonly IWlEglSurface? _waylandSurface;
    readonly IMetalLayerSurface? _metalSurface;
    readonly ulong[] _imageAvailableSemaphores;
    readonly VulkanSubmission?[] _acquireWaits = new VulkanSubmission?[VulkanDevice.MaxFramesInFlight];
    readonly bool _wayland;
    internal bool LastPresentAccepted { get; private set; } = true;
    internal uint AcquireWaitStage => _images[_acquiredImageIndex].AcquireWaitStage;
    ulong[] _renderFinishedSemaphores = Array.Empty<ulong>();

    IntPtr _boundNativeWindow;
    ulong _vkSurface;
    ulong _swapchain;
    uint _vkFormat = VkConstants.VK_FORMAT_B8G8R8A8_UNORM;
    GpuTextureFormat _format = GpuTextureFormat.Bgra8Unorm;
    PixelSize _requestedSize;
    PixelSize _appliedSize;
    PixelSize _extent;
    VulkanTexture[] _images = Array.Empty<VulkanTexture>();
    VulkanTexture? _stagingRenderTarget;
    bool _directRender = true;
    bool _canReadSwapchainImage = true;

    int _syncIndex;
    int _acquiredImageIndex = -1;
    int _acquiredSyncIndex = -1;
    bool _needsRecreate;
    bool _recreateOnSuboptimal;
    bool _win32GpuPresented;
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
        _ohosSurface = surface.GetFeature<IOhosWindowSurface>();
        _androidSurface = _ohosSurface is null ? surface.GetFeature<IAndroidWindowSurface>() : null;
        _win32Surface = _ohosSurface is null && _androidSurface is null ? surface.GetFeature<IWin32WindowSurface>() : null;
        _x11Surface = _ohosSurface is null && _androidSurface is null && _win32Surface is null ? surface.GetFeature<IX11WindowSurface>() : null;
        _waylandSurface = _ohosSurface is null && _androidSurface is null && _win32Surface is null && _x11Surface is null ? surface.GetFeature<IWlEglSurface>() : null;
        _metalSurface = _ohosSurface is null && _androidSurface is null && _win32Surface is null && _x11Surface is null && _waylandSurface is null ? surface.GetFeature<IMetalLayerSurface>() : null;
        _wayland = _waylandSurface is not null;
        _boundNativeWindow = boundNativeWindow;
        _vkSurface = vkSurface;
        _requestedSize = size;

        _imageAvailableSemaphores = new ulong[VulkanDevice.MaxFramesInFlight];
        try
        {
            for (int i = 0; i < VulkanDevice.MaxFramesInFlight; i++)
                _imageAvailableSemaphores[i] = CreateSemaphore(device);

            if (_vkSurface != 0 && size.Width > 0 && size.Height > 0)
                RecreateSwapchain();
            surface.Releasing += DestroySurfaceAndSwapchain;
        }
        catch
        {
            Release();
            throw;
        }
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
        if (nativeWindow != IntPtr.Zero &&
            !VulkanDevice.TryCreateVkSurface(device.InstanceApi, surface, out vkSurface, out nativeWindow))
            throw new GpuException("Vulkan could not create a presentation surface for the native window.");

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

    /// <summary>1 跟随刷新率（Wayland 优先 Mailbox，其他平台 FIFO），0 允许 Immediate。</summary>
    public int SwapInterval
    {
        get => _swapInterval;
        set => _swapInterval = value <= 0 ? 0 : 1;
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
        _requestedSize = size;
    }

    public override GpuTexture? AcquireNextTexture()
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(VulkanSwapchain));
        if (_device.IsLost) return null;

        if (!EnsureSurfaceBound()) return null;

        var targetSize = _requestedSize.Width > 0 && _requestedSize.Height > 0 ? _requestedSize : _surface.Size;
        if (targetSize.Width <= 0 || targetSize.Height <= 0) return null;
        _requestedSize = targetSize;

        // 一轮布局中往返调整大小或交换间隔无需等待设备空闲。协议要求重建时仍须执行。
        if (_swapchain == 0 || _needsRecreate || targetSize != _appliedSize || _appliedSwapInterval != _swapInterval)
        {
            if (!RecreateSwapchain()) return null;
        }

        if (_wayland && !_device.CanBeginCommands) return null;

        // 取消录制时图像和已发信号的 acquire 信号量仍属于本交换链；下一次录制继续使用它们。
        if (_acquiredSyncIndex >= 0)
            return _directRender ? _images[_acquiredImageIndex] : _stagingRenderTarget;

        // Acquire 在 BeginCommands 之前执行，多个窗口也不一定按照设备的帧槽顺序提交。
        // 只有上一次等待此信号量的提交已完成，才可再次用它取图。
        if (_acquireWaits[_syncIndex] is { IsCompleted: false } previous)
        {
            if (_wayland) return null;
            previous.Wait();
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            uint imageIndex = 0;
            int syncSlot = _syncIndex;
            int res = _device.DeviceApi.AcquireNextImageKHR(
                _device.Handle,
                _swapchain,
                // Wayland 窗口隐藏或合成器暂停时，事件线程仍需处理输入、重配和关闭。
                _wayland ? 0UL : ulong.MaxValue,
                _imageAvailableSemaphores[syncSlot],
                0,
                &imageIndex);

            if (AcceptSwapchainResult(res))
            {
                _acquiredImageIndex = (int)imageIndex;
                _acquiredSyncIndex = syncSlot;
                return _directRender ? _images[_acquiredImageIndex] : _stagingRenderTarget;
            }
            if (res is VkConstants.VK_NOT_READY or VkConstants.VK_TIMEOUT) return null;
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

    internal bool PreparePresent(VulkanCommandList commands)
    {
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
            _lastCapturedReadback = (VulkanReadback)commands.ReadTexture(sourceImg, new PixelRect(0, 0, _extent.Width, _extent.Height));
            _lastCapturedSize = _extent;
            _lastCapturedFormat = sourceImg.Format;
        }

        commands.TransitionImage(swapImg, VkConstants.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR, preserveContents: true);
        return true;
    }

    internal void OnSubmitted(VulkanSubmission submission)
    {
        // 队列已消费全部 acquire 等待。即使稍后某个窗口的 present 失败，也不能再次等待。
        _acquireWaits[_acquiredSyncIndex] = submission;
        _acquiredSyncIndex = -1;
    }

    bool AcceptSwapchainResult(int result)
    {
        if (result == VkConstants.VK_SUCCESS) return true;
        if (result != VkConstants.VK_SUBOPTIMAL_KHR) return false;
        if (_recreateOnSuboptimal) _needsRecreate = true;
        return true;
    }

    internal void SubmitPresent()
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
        LastPresentAccepted = AcceptSwapchainResult(res);
        _acquiredImageIndex = -1;
        _syncIndex = (_syncIndex + 1) % VulkanDevice.MaxFramesInFlight;
        if (LastPresentAccepted)
        {
            _win32Surface?.NotifyGpuFramePresented();
            return;
        }
        if (res == VkConstants.VK_ERROR_OUT_OF_DATE_KHR)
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

    bool TryResolveNativeWindow(out IntPtr nativeWindowHandle)
    {
        if (_ohosSurface is not null) { nativeWindowHandle = _ohosSurface.OhNativeWindow; return true; }
        if (_androidSurface is not null) { nativeWindowHandle = _androidSurface.ANativeWindow; return true; }
        if (_win32Surface is not null) { nativeWindowHandle = _win32Surface.Hwnd; return true; }
        if (_x11Surface is not null) { nativeWindowHandle = _x11Surface.Window; return true; }
        if (_waylandSurface is not null) { nativeWindowHandle = _waylandSurface.WlSurface; return true; }
        if (_metalSurface is not null) { nativeWindowHandle = _metalSurface.MetalLayer; return true; }
        nativeWindowHandle = IntPtr.Zero;
        return false;
    }

    bool EnsureSurfaceBound()
    {
        if (!TryResolveNativeWindow(out IntPtr currentWindow))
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
            throw new GpuException("Vulkan could not bind the new presentation surface.");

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
            throw new GpuException("Vulkan surface queries are unavailable.");

        // 确认当前设备的队列族支持呈现到此表面（多 GPU 场景保护）
        if (instApi.GetPhysicalDeviceSurfaceSupportKHR != null)
        {
            uint supported = 0;
            VulkanFormats.Check(instApi.GetPhysicalDeviceSurfaceSupportKHR(
                _device.PhysicalDevice, _device.QueueFamilyIndex, _vkSurface, &supported),
                "vkGetPhysicalDeviceSurfaceSupportKHR", _device);
            if (supported == 0)
                throw new GpuException("The selected Vulkan queue cannot present to this window.");
        }

        // 取图时也可能发现交换链过期。最小化期间 extent 为零，保留旧资源，等下次可绘制时再替换。
        _needsRecreate = true;
        VkSurfaceCapabilitiesKHR caps;
        int capabilities = instApi.GetPhysicalDeviceSurfaceCapabilitiesKHR(_device.PhysicalDevice, _vkSurface, &caps);
        // 已呈现的表面丢失时重新绑定；全新表面也无法查询能力时由后端回退，避免首帧无限重试。
        if (capabilities == VkConstants.VK_ERROR_SURFACE_LOST_KHR && _swapchain != 0)
        {
            DestroySurfaceAndSwapchain();
            return false;
        }
        VulkanFormats.Check(capabilities, "vkGetPhysicalDeviceSurfaceCapabilitiesKHR", _device);

        VkExtent2D extent = SelectImageExtent(caps, _requestedSize, _androidSurface is not null);
        if (extent.width == 0 || extent.height == 0) return false;

        SelectSurfaceFormat(instApi, out uint vkFormat, out uint colorSpace, out GpuTextureFormat gpuFormat);
        uint presentMode = SelectPresentMode(instApi, _swapInterval);
        uint compositeAlpha = SelectCompositeAlpha(caps.supportedCompositeAlpha);

        uint imageCount = SelectImageCount(caps, _androidSurface is not null);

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
        if (oldSwapchain != 0)
        {
            DrainSwapchain();
            DestroySwapchainImagesOnly();
        }
        var createInfo = new VkSwapchainCreateInfoKHR
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR,
            surface = _vkSurface,
            minImageCount = imageCount,
            imageFormat = vkFormat,
            imageColorSpace = colorSpace,
            imageExtent = extent,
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

        if (res == VkConstants.VK_ERROR_OUT_OF_DATE_KHR) return false;
        if (res == VkConstants.VK_ERROR_SURFACE_LOST_KHR && oldSwapchain != 0)
        {
            DestroySurfaceAndSwapchain();
            return false;
        }
        VulkanFormats.Check(res, "vkCreateSwapchainKHR", _device);

        _swapchain = newSwapchain;
        _vkFormat = vkFormat;
        _format = gpuFormat;
        _extent = new PixelSize((int)extent.width, (int)extent.height);
        _appliedSize = _requestedSize;
        _appliedSwapInterval = _swapInterval;
        _recreateOnSuboptimal = ShouldRecreateOnSuboptimal(_androidSurface is not null, preTransform, caps.currentTransform);

        uint scCount = 0;
        VulkanFormats.Check(devApi.GetSwapchainImagesKHR(_device.Handle, _swapchain, &scCount, null), "vkGetSwapchainImagesKHR(count)", _device);
        if (scCount == 0) throw new GpuException("The Vulkan swapchain has no images.");
        Span<ulong> rawImages = scCount <= 16 ? stackalloc ulong[(int)scCount] : new ulong[scCount];
        fixed (ulong* pImgs = rawImages)
            VulkanFormats.Check(devApi.GetSwapchainImagesKHR(_device.Handle, _swapchain, &scCount, pImgs), "vkGetSwapchainImagesKHR", _device);

        var texDesc = new GpuTextureDesc(_extent.Width, _extent.Height, gpuFormat, GpuTextureUsage.RenderTarget);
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
                new GpuTextureDesc(_extent.Width, _extent.Height, gpuFormat, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled));
        }
        _needsRecreate = false;
        // 交换链就绪后由 GPU 直接呈现，避免 WM_PAINT 再用 GDI 覆盖窗口。
        SetWin32GpuPresented(true);
        if (VulkanDiagnostics.Enabled)
        {
            VulkanDiagnostics.Write(VulkanDiagnostics.DescribeSwapchain(scCount, imageCount, caps.minImageCount,
                caps.maxImageCount, extent.width, extent.height, vkFormat, presentMode, _directRender));
        }
        return true;
    }

    void SelectSurfaceFormat(VulkanInstanceApi instApi, out uint vkFormat, out uint colorSpace, out GpuTextureFormat gpuFormat)
    {
        vkFormat = VkConstants.VK_FORMAT_B8G8R8A8_UNORM;
        colorSpace = VkConstants.VK_COLOR_SPACE_SRGB_NONLINEAR_KHR;
        gpuFormat = GpuTextureFormat.Bgra8Unorm;

        uint count = 0;
        VulkanFormats.Check(instApi.GetPhysicalDeviceSurfaceFormatsKHR(_device.PhysicalDevice, _vkSurface, &count, null),
            "vkGetPhysicalDeviceSurfaceFormatsKHR(count)", _device);
        if (count == 0) throw new GpuException("No Vulkan presentation format is available.");

        Span<VkSurfaceFormatKHR> formats = count <= 32 ? stackalloc VkSurfaceFormatKHR[(int)count] : new VkSurfaceFormatKHR[count];
        fixed (VkSurfaceFormatKHR* pFormats = formats)
        {
            VulkanFormats.Check(instApi.GetPhysicalDeviceSurfaceFormatsKHR(_device.PhysicalDevice, _vkSurface, &count, pFormats),
                "vkGetPhysicalDeviceSurfaceFormatsKHR", _device);
        }

        formats = formats[..(int)count];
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

    // Android 由合成器旋转时，每帧都可能返回 SUBOPTIMAL。重建不会消除变换差异，
    // 仍由窗口尺寸变化或 OUT_OF_DATE 触发重建。
    internal static bool ShouldRecreateOnSuboptimal(bool android, uint preTransform, uint currentTransform)
        => !android || preTransform == currentTransform;

    // 每张整屏图像在高分屏手机上约 17 MiB，Android 因此不在 minImageCount 之上再加一张（下限 3）。
    // 本类每条交换链同一时刻至多持有一张图像（取图、提交、呈现后才再取），取图时已持有 0 张，
    // 不超过 imageCount − minImageCount，imageCount 等于 minImageCount 时仍可无限超时等待。
    // maxImageCount 为 0 表示无上限。
    internal static uint SelectImageCount(in VkSurfaceCapabilitiesKHR caps, bool android)
    {
        uint count = android ? Math.Max(3u, caps.minImageCount) : caps.minImageCount + 1;
        return caps.maxImageCount > 0 ? Math.Min(count, caps.maxImageCount) : count;
    }

    internal static VkExtent2D SelectImageExtent(in VkSurfaceCapabilitiesKHR caps, PixelSize size, bool android)
    {
        VkExtent2D extent = caps.currentExtent;
        if (extent.width == 0 || extent.height == 0) return default;

        // Android 旋转后 currentExtent 可能仍是上一帧的尺寸。按 SurfaceChanged 给出的像素尺寸建链，
        // 否则系统会把旧方向的图像拉伸到新窗口。其他平台仍遵守固定的 currentExtent。
        bool useWidth = android || extent.width == uint.MaxValue;
        bool useHeight = android || extent.height == uint.MaxValue;
        if ((useWidth || useHeight) && size.IsEmpty) return default;
        if (useWidth)
            extent.width = Clamp((uint)size.Width, caps.minImageExtent.width, caps.maxImageExtent.width);
        if (useHeight)
            extent.height = Clamp((uint)size.Height, caps.minImageExtent.height, caps.maxImageExtent.height);
        return extent;
    }

    uint SelectPresentMode(VulkanInstanceApi instApi, int swapInterval)
    {
        if (swapInterval >= 1 && !_wayland) return VkConstants.VK_PRESENT_MODE_FIFO_KHR;

        uint count = 0;
        if (instApi.GetPhysicalDeviceSurfacePresentModesKHR(_device.PhysicalDevice, _vkSurface, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return VkConstants.VK_PRESENT_MODE_FIFO_KHR;

        Span<uint> modes = count <= 16 ? stackalloc uint[(int)count] : new uint[count];
        fixed (uint* pModes = modes)
        {
            if (instApi.GetPhysicalDeviceSurfacePresentModesKHR(_device.PhysicalDevice, _vkSurface, &count, pModes) != VkConstants.VK_SUCCESS)
                return VkConstants.VK_PRESENT_MODE_FIFO_KHR;
        }

        return SelectPresentMode(modes[..(int)count], swapInterval, _wayland);
    }

    internal static uint SelectPresentMode(ReadOnlySpan<uint> modes, int swapInterval, bool wayland)
    {
        // Wayland 已由 wl_surface.frame 限速。额外的 FIFO 屏障可能再等一次刷新，
        // Mailbox 保留最新帧并仍在垂直同步时显示。未通告 Mailbox 时不能擅自关闭垂直同步。
        if ((wayland || swapInterval == 0) && modes.Contains(VkConstants.VK_PRESENT_MODE_MAILBOX_KHR))
            return VkConstants.VK_PRESENT_MODE_MAILBOX_KHR;
        if (swapInterval == 0 && modes.Contains(VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR))
            return VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR;
        return VkConstants.VK_PRESENT_MODE_FIFO_KHR;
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

    void DrainSwapchain()
    {
        if (_swapchain == 0 || _device.IsDisposed) return;
        // 已取图但录制被取消时，没有队列提交消费 acquire 信号量。重建前补一次只等待的提交，
        // 使信号量回到未发信号状态。正常帧和首次创建均不经过此路径。
        if (_acquiredSyncIndex >= 0 && !_device.IsLost)
        {
            ulong semaphore = CurrentImageAvailableSemaphore;
            uint stage = VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
            var wait = new VkSubmitInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_SUBMIT_INFO,
                waitSemaphoreCount = 1,
                pWaitSemaphores = &semaphore,
                pWaitDstStageMask = &stage,
            };
            VulkanFormats.Check(_device.DeviceApi.QueueSubmit(_device.Queue, 1, &wait, 0), "vkQueueSubmit(acquire)", _device);
            _acquiredSyncIndex = -1;
        }
        // 丢失设备时不再提交新工作，但仍要终结在途操作，之后才能释放信号量与交换链。
        _device.WaitIdle();
        Array.Clear(_acquireWaits);
    }

    void SetWin32GpuPresented(bool active)
    {
        if (_win32Surface is null || _win32GpuPresented == active) return;
        _win32GpuPresented = active;
        _win32Surface.SetGpuPresented(active);
    }

    void DestroySurfaceAndSwapchain()
    {
        SetWin32GpuPresented(false);
        try
        {
            DrainSwapchain();
        }
        catch (GpuException) when (_device.IsLost)
        {
            // 隐藏、换屏和关闭在绘制调用之外发生。若回收旧交换链时才发现设备丢失，
            // MarkLost 已通知后端回退。仍需清理在途资源，不能中断原生表面的销毁。
            _device.WaitIdle();
            Array.Clear(_acquireWaits);
        }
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
        _surface.Releasing -= DestroySurfaceAndSwapchain;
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
