using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// Vulkan 1.0 GPU 设备实现。
/// <list type="bullet">
/// <item>动态探测并装载系统 Vulkan Loader（支持 <c>libvulkan.so.1</c> / <c>libvulkan.so</c> / <c>vulkan-1.dll</c> /
/// <c>libvulkan.1.dylib</c> / <c>libMoltenVK.dylib</c> 与 <c>AWAUI_VULKAN_LIBRARY</c> 覆盖）。</item>
/// <item>内置 4 个预编译 SPIR-V 1.0 着色器模块（<c>Quad</c>、<c>QuadFast</c>、<c>QuadFilter</c>），零运行时编译。</item>
/// <item>支持 3 帧并发环形槽位（独立 CommandPool / Fence / DescriptorPool / 持久映射 UploadRing / 可选 GPU 时间戳查询）。</item>
/// <item>支持六大平台原生表面扩展（HarmonyOS / Android / Win32 / X11 / Wayland / Metal）。</item>
/// </list>
/// </summary>
public sealed unsafe class VulkanDevice : GpuDevice
{
    internal const int MaxFramesInFlight = 3;
    internal const int DescriptorSetsPerPool = 256;
    internal const int DefaultUploadChunkSize = 512 * 1024;
    internal const int MaxUploadChunkGrowSize = 4 * 1024 * 1024;
    internal const long MaxRetainedUploadBytesPerSlot = 16L * 1024 * 1024;
    internal const long UploadChunkIdleTtlEpochs = 120;
    internal const int MaxPooledReadbackBuffers = 4;
    internal const uint PushConstantSize = 32; // GpuQuadUniforms: 2 × vec4

    static readonly byte[] s_mainEntryName = { (byte)'m', (byte)'a', (byte)'i', (byte)'n', 0 };
    static readonly object s_supportLock = new();
    static bool? s_isSupported;

    readonly VulkanLoader _loader;
    readonly VulkanInstanceApi _instanceApi;
    readonly VulkanDeviceApi _api;
    readonly IntPtr _instance;
    readonly IntPtr _physicalDevice;
    readonly IntPtr _device;
    readonly IntPtr _queue;
    readonly uint _queueFamilyIndex;
    readonly string _name;
    readonly GpuCapabilities _capabilities;
    readonly VkPhysicalDeviceMemoryProperties _memoryProperties;
    readonly float _timestampPeriod;
    readonly bool _supportsSwapchain;
    readonly int _minStorageBufferOffsetAlignment;
    readonly int _optimalBufferCopyOffsetAlignment;
    readonly bool _hasExternalMemoryFd;
    readonly bool _hasExternalMemoryDmaBuf;
    readonly bool _hasExternalMemoryWin32;
    readonly bool _hasExternalMemoryAhb;
    readonly bool _hasExternalSemaphore;
    readonly bool _hasDedicatedAllocation;
    readonly byte[] _deviceUuid;
    readonly byte[] _adapterLuid;
    readonly GpuDeviceInteropInfo _interopInfo;

    // Shared immutable pipeline state
    readonly ulong _linearSampler;
    readonly ulong _descriptorSetLayout;
    readonly ulong _pipelineLayout;
    readonly ulong _pipelineCache;
    readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, UIntPtr*, void*, int> _getPipelineCacheData;
    readonly string? _pipelineCachePath;
    bool _pipelineCacheDirty;
    readonly ulong _vertShader;
    readonly ulong _fragShader;
    readonly ulong _fragFastShader;
    readonly ulong _fragFilterShader;
    readonly ulong _perspectiveVertShader;
    readonly ulong _perspectiveFragShader;
    readonly ulong _triangleMeshVertShader;
    readonly ulong _triangleMeshFragShader;

    // Dummy fallback resources for unbound descriptor slots
    readonly VulkanTexture _dummyTexture;
    readonly VulkanUploadBuffer _dummyBuffer;

    // Caches & pools
    readonly Dictionary<(GpuTextureFormat Format, GpuLoadAction Load), ulong> _renderPasses = new();
    readonly Dictionary<(GpuPipelineKind Kind, GpuBlendState Blend, GpuTextureFormat Format), ulong> _pipelines = new();
    readonly List<PooledReadbackBuffer> _readbackPool = new();

    // Frame slots (3 frames in flight)
    internal readonly FrameSlot[] Slots;
    int _nextSlot;
    int _recordingSlot = -1;
    int _lastSubmittedSlot = -1;

    // Texture layout tracking (flushed in one batched zero-alloc barrier before each RenderPass)
    readonly HashSet<VulkanTexture> _uninitializedTextures = new();
    readonly HashSet<VulkanTexture> _dirtySampledTextures = new();
    VkImageMemoryBarrier[] _barrierScratch = new VkImageMemoryBarrier[16];

    bool _lost;
    bool _disposed;

    VulkanDevice(
        VulkanLoader loader,
        VulkanInstanceApi instanceApi,
        VulkanDeviceApi deviceApi,
        IntPtr instance,
        IntPtr physicalDevice,
        IntPtr device,
        IntPtr queue,
        uint queueFamilyIndex,
        string name,
        GpuCapabilities capabilities,
        VkPhysicalDeviceMemoryProperties memoryProperties,
        float timestampPeriod,
        bool supportsSwapchain,
        int minStorageBufferOffsetAlignment,
        int optimalBufferCopyOffsetAlignment,
        bool hasExternalMemoryFd,
        bool hasExternalMemoryDmaBuf,
        bool hasExternalMemoryWin32,
        bool hasExternalMemoryAhb,
        bool hasExternalSemaphore,
        bool hasDedicatedAllocation,
        byte[] deviceUuid,
        byte[] adapterLuid,
        string? pipelineCachePath)
    {
        _loader = loader;
        _instanceApi = instanceApi;
        _api = deviceApi;
        _instance = instance;
        _physicalDevice = physicalDevice;
        _device = device;
        _queue = queue;
        _queueFamilyIndex = queueFamilyIndex;
        _name = name;
        _capabilities = capabilities;
        _memoryProperties = memoryProperties;
        _timestampPeriod = timestampPeriod;
        _supportsSwapchain = supportsSwapchain;
        _minStorageBufferOffsetAlignment = Math.Max(16, minStorageBufferOffsetAlignment);
        _optimalBufferCopyOffsetAlignment = Math.Max(4, optimalBufferCopyOffsetAlignment);
        _hasExternalMemoryFd = hasExternalMemoryFd;
        _hasExternalMemoryDmaBuf = hasExternalMemoryDmaBuf;
        _hasExternalMemoryWin32 = hasExternalMemoryWin32;
        _hasExternalMemoryAhb = hasExternalMemoryAhb;
        _hasExternalSemaphore = hasExternalSemaphore;
        _hasDedicatedAllocation = hasDedicatedAllocation;
        _deviceUuid = deviceUuid;
        _adapterLuid = adapterLuid;
        _pipelineCachePath = pipelineCachePath;
        _getPipelineCacheData = (delegate* unmanaged[Stdcall]<IntPtr, ulong, UIntPtr*, void*, int>)
            GetOptionalDeviceProc(instanceApi, device, "vkGetPipelineCacheData");
        _interopInfo = BuildInteropInfo(
            device,
            hasExternalMemoryFd,
            hasExternalMemoryDmaBuf,
            hasExternalMemoryWin32,
            hasExternalMemoryAhb,
            hasExternalSemaphore,
            deviceUuid,
            adapterLuid);

        try
        {
            _linearSampler = CreateLinearSampler();
            _descriptorSetLayout = CreateDescriptorSetLayout(_linearSampler);
            _pipelineLayout = CreatePipelineLayout(_descriptorSetLayout);
            _pipelineCache = CreatePipelineCache();
            _vertShader = CreateShaderModule(VulkanShaders.QuadVertexSpv);
            _fragShader = CreateShaderModule(VulkanShaders.QuadFragmentSpv);
            _fragFastShader = CreateShaderModule(VulkanShaders.QuadFastFragmentSpv);
            _fragFilterShader = CreateShaderModule(VulkanShaders.QuadFilterFragmentSpv);
            _perspectiveVertShader = CreateShaderModule(VulkanShaders.PerspectiveQuadVertexSpv);
            _perspectiveFragShader = CreateShaderModule(VulkanShaders.PerspectiveQuadFragmentSpv);
            _triangleMeshVertShader = CreateShaderModule(VulkanShaders.TriangleMeshVertexSpv);
            _triangleMeshFragShader = CreateShaderModule(VulkanShaders.TriangleMeshFragmentSpv);

            Slots = new FrameSlot[MaxFramesInFlight];
            for (int i = 0; i < MaxFramesInFlight; i++)
                Slots[i] = new FrameSlot(this, capabilities.SupportsGpuTimestamps);

            _dummyBuffer = CreateUploadBuffer(256);
            new Span<byte>(_dummyBuffer.MappedPtr, 256).Clear();
            _dummyTexture = CreateTextureCore(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled));
            InitializeDummyTexture(_dummyTexture);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>当前进程能否加载 Vulkan Loader 并找到可用的图形物理设备。</summary>
    public static bool IsSupported
    {
        get
        {
            lock (s_supportLock)
            {
                if (s_isSupported.HasValue) return s_isSupported.Value;
                s_isSupported = ProbeSupported();
                return s_isSupported.Value;
            }
        }
    }

    /// <summary>重新探测 Vulkan 支持状态（例如测试修改 <c>AWAUI_VULKAN_LIBRARY</c> 环境变量后）。</summary>
    internal static void ResetSupportProbeCache()
    {
        lock (s_supportLock) s_isSupported = null;
    }

    static bool ProbeSupported()
    {
        try
        {
            using var dev = TryCreate();
            return dev is not null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>创建默认 Vulkan 设备（优先独立 GPU → 集成 GPU → 虚拟 GPU → CPU 软件实现）。</summary>
    public static VulkanDevice Create() => CreateInternal(surface: null);

    /// <summary>尝试创建 Vulkan 设备；系统没有 Vulkan 驱动或初始化失败时返回 null。</summary>
    public static VulkanDevice? TryCreate()
    {
        try { return CreateInternal(surface: null); }
        catch (NotSupportedException) { return null; }
        catch (GpuException) { return null; }
    }

    /// <summary>为给定原生表面创建 Vulkan 设备（优先选择支持该表面呈现的物理设备与队列族）。</summary>
    public static VulkanDevice CreateForSurface(NativeSurface surface)
    {
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        return CreateInternal(surface);
    }

    static VulkanDevice CreateInternal(NativeSurface? surface)
    {
        var loader = VulkanLoader.TryLoad();
        if (loader is null)
            throw new NotSupportedException("Vulkan loader library (libvulkan / vulkan-1.dll / libMoltenVK) was not found.");

        var availableInstanceExts = loader.EnumerateInstanceExtensions();
        var enabledInstanceExts = new List<string>(8);
        bool portabilityEnum = false;

        if (availableInstanceExts.Contains(VkConstants.VK_KHR_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_KHR_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_OHOS_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_OHOS_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_KHR_ANDROID_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_KHR_ANDROID_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_KHR_WIN32_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_KHR_WIN32_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_KHR_XLIB_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_KHR_XLIB_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_EXT_METAL_SURFACE_EXTENSION_NAME))
            enabledInstanceExts.Add(VkConstants.VK_EXT_METAL_SURFACE_EXTENSION_NAME);
        if (availableInstanceExts.Contains(VkConstants.VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME))
        {
            enabledInstanceExts.Add(VkConstants.VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME);
            portabilityEnum = true;
        }
        bool hasProps2 = availableInstanceExts.Contains(VkConstants.VK_KHR_GET_PHYSICAL_DEVICE_PROPERTIES_2_EXTENSION_NAME);
        if (hasProps2)
            enabledInstanceExts.Add(VkConstants.VK_KHR_GET_PHYSICAL_DEVICE_PROPERTIES_2_EXTENSION_NAME);
        bool hasExtMemCaps = hasProps2 && availableInstanceExts.Contains(VkConstants.VK_KHR_EXTERNAL_MEMORY_CAPABILITIES_EXTENSION_NAME);
        if (hasExtMemCaps)
            enabledInstanceExts.Add(VkConstants.VK_KHR_EXTERNAL_MEMORY_CAPABILITIES_EXTENSION_NAME);
        bool hasExtSemCaps = hasProps2 && availableInstanceExts.Contains(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_CAPABILITIES_EXTENSION_NAME);
        if (hasExtSemCaps)
            enabledInstanceExts.Add(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_CAPABILITIES_EXTENSION_NAME);

        IntPtr instance = CreateVkInstance(loader, enabledInstanceExts, portabilityEnum);
        VulkanInstanceApi instanceApi;
        try
        {
            instanceApi = new VulkanInstanceApi(loader, instance);
        }
        catch (Exception ex)
        {
            throw new GpuException($"Failed to resolve Vulkan instance entry points: {ex.Message}");
        }

        ulong probeSurface = 0;
        IntPtr device = IntPtr.Zero;
        VulkanDeviceApi? deviceApi = null;
        IntPtr physicalDevice;
        uint queueFamilyIndex;
        IntPtr queue;
        string deviceName;
        string? diagnostics = null;
        GpuCapabilities caps;
        VkPhysicalDeviceMemoryProperties memProps;
        float timestampPeriod;
        bool supportsSwapchain;
        int minSsboAlign;
        int optCopyAlign;
        bool hasExtMemFd = false;
        bool hasExtMemDmaBuf = false;
        bool hasExtMemWin32 = false;
        bool hasExtMemAhb = false;
        bool hasExtSemAny = false;
        bool hasDedicatedAlloc = false;
        byte[] deviceUuid = Array.Empty<byte>();
        byte[] adapterLuid = Array.Empty<byte>();
        string? pipelineCachePath = null;

        try
        {
            if (surface is not null)
                TryCreateVkSurface(instanceApi, surface, out probeSurface, out _);

            if (!SelectPhysicalDevice(
                instanceApi,
                probeSurface,
                out physicalDevice,
                out queueFamilyIndex,
                out VkPhysicalDeviceProperties props,
                out VkQueueFamilyProperties queueProps,
                out HashSet<string> deviceExts))
            {
                throw new NotSupportedException("No suitable Vulkan graphics physical device was found.");
            }
            pipelineCachePath = BuildPipelineCachePath(&props);

            if (hasProps2 && instanceApi.GetPhysicalDeviceProperties2KHR != null)
            {
                VkPhysicalDeviceIDProperties idProps = default;
                idProps.sType = VkConstants.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES;
                VkPhysicalDeviceProperties2 props2 = default;
                props2.sType = VkConstants.VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2;
                props2.pNext = &idProps;
                instanceApi.GetPhysicalDeviceProperties2KHR(physicalDevice, &props2);

                deviceUuid = new byte[VkConstants.VK_UUID_SIZE];
                for (int i = 0; i < deviceUuid.Length; i++)
                    deviceUuid[i] = idProps.deviceUUID[i];

                if (idProps.deviceLUIDValid != 0)
                {
                    adapterLuid = new byte[VkConstants.VK_LUID_SIZE];
                    for (int i = 0; i < adapterLuid.Length; i++)
                        adapterLuid[i] = idProps.deviceLUID[i];
                }
            }

            var enabledDeviceExts = new List<string>(12);
            supportsSwapchain = deviceExts.Contains(VkConstants.VK_KHR_SWAPCHAIN_EXTENSION_NAME);
            if (supportsSwapchain)
                enabledDeviceExts.Add(VkConstants.VK_KHR_SWAPCHAIN_EXTENSION_NAME);
            if (deviceExts.Contains(VkConstants.VK_KHR_PORTABILITY_SUBSET_EXTENSION_NAME))
                enabledDeviceExts.Add(VkConstants.VK_KHR_PORTABILITY_SUBSET_EXTENSION_NAME);

            bool hasGetMemReq2 = deviceExts.Contains(VkConstants.VK_KHR_GET_MEMORY_REQUIREMENTS_2_EXTENSION_NAME);
            if (hasGetMemReq2)
                enabledDeviceExts.Add(VkConstants.VK_KHR_GET_MEMORY_REQUIREMENTS_2_EXTENSION_NAME);
            hasDedicatedAlloc = hasGetMemReq2 && deviceExts.Contains(VkConstants.VK_KHR_DEDICATED_ALLOCATION_EXTENSION_NAME);
            if (hasDedicatedAlloc)
                enabledDeviceExts.Add(VkConstants.VK_KHR_DEDICATED_ALLOCATION_EXTENSION_NAME);

            bool hasExtMem = hasExtMemCaps && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_MEMORY_EXTENSION_NAME);
            if (hasExtMem)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_MEMORY_EXTENSION_NAME);

            hasExtMemFd = hasExtMem && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME);
            if (hasExtMemFd)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME);

            hasExtMemDmaBuf = hasExtMemFd && deviceExts.Contains(VkConstants.VK_EXT_EXTERNAL_MEMORY_DMA_BUF_EXTENSION_NAME);
            if (hasExtMemDmaBuf)
                enabledDeviceExts.Add(VkConstants.VK_EXT_EXTERNAL_MEMORY_DMA_BUF_EXTENSION_NAME);

            hasExtMemWin32 = hasExtMem && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_MEMORY_WIN32_EXTENSION_NAME);
            if (hasExtMemWin32)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_MEMORY_WIN32_EXTENSION_NAME);

            hasExtMemAhb = hasExtMem
                && hasDedicatedAlloc
                && deviceExts.Contains(VkConstants.VK_ANDROID_EXTERNAL_MEMORY_ANDROID_HARDWARE_BUFFER_EXTENSION_NAME)
                && deviceExts.Contains(VkConstants.VK_KHR_SAMPLER_YCBCR_CONVERSION_EXTENSION_NAME)
                && deviceExts.Contains(VkConstants.VK_KHR_MAINTENANCE1_EXTENSION_NAME)
                && deviceExts.Contains(VkConstants.VK_KHR_BIND_MEMORY_2_EXTENSION_NAME)
                && deviceExts.Contains(VkConstants.VK_EXT_QUEUE_FAMILY_FOREIGN_EXTENSION_NAME);
            if (hasExtMemAhb)
            {
                enabledDeviceExts.Add(VkConstants.VK_KHR_MAINTENANCE1_EXTENSION_NAME);
                enabledDeviceExts.Add(VkConstants.VK_KHR_BIND_MEMORY_2_EXTENSION_NAME);
                enabledDeviceExts.Add(VkConstants.VK_KHR_SAMPLER_YCBCR_CONVERSION_EXTENSION_NAME);
                enabledDeviceExts.Add(VkConstants.VK_EXT_QUEUE_FAMILY_FOREIGN_EXTENSION_NAME);
                enabledDeviceExts.Add(VkConstants.VK_ANDROID_EXTERNAL_MEMORY_ANDROID_HARDWARE_BUFFER_EXTENSION_NAME);
            }

            bool hasExtSem = hasExtSemCaps && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_EXTENSION_NAME);
            if (hasExtSem)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_EXTENSION_NAME);
            bool hasExtSemFd = hasExtSem && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_FD_EXTENSION_NAME);
            if (hasExtSemFd)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_FD_EXTENSION_NAME);
            bool hasExtSemWin32 = hasExtSem && deviceExts.Contains(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_WIN32_EXTENSION_NAME);
            if (hasExtSemWin32)
                enabledDeviceExts.Add(VkConstants.VK_KHR_EXTERNAL_SEMAPHORE_WIN32_EXTENSION_NAME);
            hasExtSemAny = hasExtSemFd || hasExtSemWin32;

            device = CreateVkDevice(instanceApi, physicalDevice, queueFamilyIndex, enabledDeviceExts);
            deviceApi = new VulkanDeviceApi(instanceApi, device);

            queue = IntPtr.Zero;
            deviceApi.GetDeviceQueue(device, queueFamilyIndex, 0, &queue);

            instanceApi.GetPhysicalDeviceMemoryProperties(physicalDevice, &memProps);

            deviceName = VulkanLoader.ReadAsciiZ(props.deviceName, (int)VkConstants.VK_MAX_PHYSICAL_DEVICE_NAME_SIZE);
            if (string.IsNullOrWhiteSpace(deviceName)) deviceName = "Vulkan Device";
            if (VulkanDiagnostics.Enabled)
            {
                diagnostics = VulkanDiagnostics.DescribeDevice(
                    deviceName, props.vendorID, props.deviceID, props.driverVersion, props.apiVersion);
            }

            int maxTexSize = (int)Math.Min(props.limits.maxImageDimension2D, 16384u);
            if (maxTexSize < 2048) maxTexSize = (int)props.limits.maxImageDimension2D;

            bool supportsTimestamps = props.limits.timestampPeriod > 0f && queueProps.timestampValidBits > 0;
            caps = new GpuCapabilities(
                maxTextureSize: maxTexSize,
                supportsGpuTimestamps: supportsTimestamps,
                supportsFramebufferFetch: false,
                supportsFusedFilterLayer: true,
                supportsSpecializedPipelines: true,
                supportsPerspectiveQuad: true,
                supportsCapsuleQuad: true,
                supportsMaxBlend: true)
            {
                SupportsTriangleMesh = true,
            };

            timestampPeriod = props.limits.timestampPeriod;
            minSsboAlign = NextPowerOfTwo((int)Math.Min(props.limits.minStorageBufferOffsetAlignment, 4096UL));
            optCopyAlign = NextPowerOfTwo((int)Math.Min(props.limits.optimalBufferCopyOffsetAlignment, 4096UL));

            if (probeSurface != 0 && instanceApi.DestroySurfaceKHR != null)
            {
                instanceApi.DestroySurfaceKHR(instance, probeSurface, null);
                probeSurface = 0;
            }
        }
        catch
        {
            if (device != IntPtr.Zero)
            {
                if (deviceApi is not null)
                    deviceApi.DestroyDevice(device, null);
                else
                {
                    var destroyDevPtr = VulkanLoader.GetProc(loader.GetInstanceProcAddr, instance, "vkDestroyDevice");
                    if (destroyDevPtr != IntPtr.Zero)
                        ((delegate* unmanaged[Stdcall]<IntPtr, void*, void>)destroyDevPtr)(device, null);
                }
            }
            if (probeSurface != 0 && instanceApi.DestroySurfaceKHR != null)
                instanceApi.DestroySurfaceKHR(instance, probeSurface, null);
            instanceApi.DestroyInstance(instance, null);
            throw;
        }

        // 所有权移交给 VulkanDevice（其构造失败时会自行调用 Dispose() 清理 device 与 instance，杜绝双重释放）
        var created = new VulkanDevice(
            loader,
            instanceApi,
            deviceApi,
            instance,
            physicalDevice,
            device,
            queue,
            queueFamilyIndex,
            deviceName,
            caps,
            memProps,
            timestampPeriod,
            supportsSwapchain,
            minSsboAlign,
            optCopyAlign,
            hasExtMemFd,
            hasExtMemDmaBuf,
            hasExtMemWin32,
            hasExtMemAhb,
            hasExtSemAny,
            hasDedicatedAlloc,
            deviceUuid,
            adapterLuid,
            pipelineCachePath);
        if (diagnostics is not null) VulkanDiagnostics.Write(diagnostics);
        return created;
    }

    static IntPtr CreateVkInstance(VulkanLoader loader, List<string> extensions, bool portabilityEnum)
    {
        var appName = Encoding.UTF8.GetBytes("AwAUI\0");
        var engineName = Encoding.UTF8.GetBytes("AwAUI.Rhi.Vulkan\0");
        var extPtrs = new IntPtr[extensions.Count];
        try
        {
            for (int i = 0; i < extensions.Count; i++)
                extPtrs[i] = Marshal.StringToHGlobalAnsi(extensions[i]);

            fixed (byte* pApp = appName)
            fixed (byte* pEng = engineName)
            fixed (IntPtr* pExts = extPtrs)
            {
                var appInfo = new VkApplicationInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_APPLICATION_INFO,
                    pApplicationName = pApp,
                    applicationVersion = VkConstants.MakeApiVersion(0, 1, 0, 0),
                    pEngineName = pEng,
                    engineVersion = VkConstants.MakeApiVersion(0, 1, 0, 0),
                    apiVersion = VkConstants.VK_API_VERSION_1_0,
                };
                var createInfo = new VkInstanceCreateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO,
                    flags = portabilityEnum ? VkConstants.VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR : 0u,
                    pApplicationInfo = &appInfo,
                    enabledExtensionCount = (uint)extensions.Count,
                    ppEnabledExtensionNames = extensions.Count > 0 ? (byte**)pExts : null,
                };
                IntPtr instance = IntPtr.Zero;
                int res = loader.CreateInstance(&createInfo, null, &instance);
                if (res != VkConstants.VK_SUCCESS || instance == IntPtr.Zero)
                    throw new GpuException($"vkCreateInstance failed (VkResult={res}).");
                return instance;
            }
        }
        finally
        {
            for (int i = 0; i < extPtrs.Length; i++)
                if (extPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(extPtrs[i]);
        }
    }

    static bool SelectPhysicalDevice(
        VulkanInstanceApi api,
        ulong probeSurface,
        out IntPtr bestDevice,
        out uint bestQueueFamily,
        out VkPhysicalDeviceProperties bestProps,
        out VkQueueFamilyProperties bestQueueProps,
        out HashSet<string> bestExts)
    {
        bestDevice = IntPtr.Zero;
        bestQueueFamily = 0;
        bestProps = default;
        bestQueueProps = default;
        bestExts = new HashSet<string>(StringComparer.Ordinal);

        uint count = 0;
        if (api.EnumeratePhysicalDevices(api.Instance, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return false;

        var devices = new IntPtr[count];
        fixed (IntPtr* pDevices = devices)
        {
            if (api.EnumeratePhysicalDevices(api.Instance, &count, pDevices) != VkConstants.VK_SUCCESS)
                return false;
        }

        int bestScore = int.MinValue;
        for (int i = 0; i < count; i++)
        {
            IntPtr pd = devices[i];
            uint qCount = 0;
            api.GetPhysicalDeviceQueueFamilyProperties(pd, &qCount, null);
            if (qCount == 0) continue;

            var qProps = new VkQueueFamilyProperties[qCount];
            fixed (VkQueueFamilyProperties* pQ = qProps)
                api.GetPhysicalDeviceQueueFamilyProperties(pd, &qCount, pQ);

            int chosenQueue = -1;
            bool chosenSupportsPresent = false;
            for (uint q = 0; q < qCount; q++)
            {
                if ((qProps[q].queueFlags & VkConstants.VK_QUEUE_GRAPHICS_BIT) == 0 || qProps[q].queueCount == 0)
                    continue;
                bool presentOk = false;
                if (probeSurface != 0 && api.GetPhysicalDeviceSurfaceSupportKHR != null)
                {
                    uint supported = 0;
                    if (api.GetPhysicalDeviceSurfaceSupportKHR(pd, q, probeSurface, &supported) == VkConstants.VK_SUCCESS && supported != 0)
                        presentOk = true;
                }
                if (chosenQueue < 0 || (presentOk && !chosenSupportsPresent))
                {
                    chosenQueue = (int)q;
                    chosenSupportsPresent = presentOk;
                }
            }
            if (chosenQueue < 0) continue;
            if (probeSurface != 0 && !chosenSupportsPresent) continue;

            VkPhysicalDeviceProperties props;
            api.GetPhysicalDeviceProperties(pd, &props);
            var exts = api.EnumerateDeviceExtensions(pd);

            int score = props.deviceType switch
            {
                VkConstants.VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU => 4000,
                VkConstants.VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU => 3000,
                VkConstants.VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU => 2000,
                VkConstants.VK_PHYSICAL_DEVICE_TYPE_CPU => 1000,
                _ => 500,
            };
            if (exts.Contains(VkConstants.VK_KHR_SWAPCHAIN_EXTENSION_NAME)) score += 200;
            if (probeSurface != 0 && chosenSupportsPresent) score += 10000;

            if (score > bestScore)
            {
                bestScore = score;
                bestDevice = pd;
                bestQueueFamily = (uint)chosenQueue;
                bestProps = props;
                bestQueueProps = qProps[chosenQueue];
                bestExts = exts;
            }
        }
        return bestDevice != IntPtr.Zero;
    }

    static IntPtr CreateVkDevice(VulkanInstanceApi api, IntPtr physicalDevice, uint queueFamilyIndex, List<string> extensions)
    {
        float priority = 1.0f;
        var extPtrs = new IntPtr[extensions.Count];
        try
        {
            for (int i = 0; i < extensions.Count; i++)
                extPtrs[i] = Marshal.StringToHGlobalAnsi(extensions[i]);

            fixed (IntPtr* pExts = extPtrs)
            {
                var qInfo = new VkDeviceQueueCreateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO,
                    queueFamilyIndex = queueFamilyIndex,
                    queueCount = 1,
                    pQueuePriorities = &priority,
                };
                var devInfo = new VkDeviceCreateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO,
                    queueCreateInfoCount = 1,
                    pQueueCreateInfos = &qInfo,
                    enabledExtensionCount = (uint)extensions.Count,
                    ppEnabledExtensionNames = extensions.Count > 0 ? (byte**)pExts : null,
                };
                IntPtr device = IntPtr.Zero;
                int res = api.CreateDevice(physicalDevice, &devInfo, null, &device);
                if (res != VkConstants.VK_SUCCESS || device == IntPtr.Zero)
                    throw new GpuException($"vkCreateDevice failed (VkResult={res}).");
                return device;
            }
        }
        finally
        {
            for (int i = 0; i < extPtrs.Length; i++)
                if (extPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(extPtrs[i]);
        }
    }

    // ---------------------------------------------------------------- Public GpuDevice API

    public override string Name => _name;
    public override string Api => "Vulkan";
    public override GpuCapabilities Capabilities => _capabilities;

    /// <summary>设备是否已进入丢失状态。</summary>
    public bool IsLost => _lost;

    internal bool IsDisposed => _disposed;
    internal IntPtr Handle => _device;
    internal IntPtr PhysicalDevice => _physicalDevice;
    internal IntPtr Queue => _queue;
    internal uint QueueFamilyIndex => _queueFamilyIndex;
    internal VulkanInstanceApi InstanceApi => _instanceApi;
    internal VulkanDeviceApi DeviceApi => _api;
    internal float TimestampPeriod => _timestampPeriod;
    internal bool SupportsSwapchain => _supportsSwapchain;
    internal int MinStorageBufferOffsetAlignment => _minStorageBufferOffsetAlignment;
    internal int OptimalBufferCopyOffsetAlignment => _optimalBufferCopyOffsetAlignment;
    internal ulong DescriptorSetLayout => _descriptorSetLayout;
    internal ulong PipelineLayout => _pipelineLayout;
    internal ulong LinearSampler => _linearSampler;
    internal VulkanTexture DummyTexture => _dummyTexture;
    internal VulkanUploadBuffer DummyBuffer => _dummyBuffer;

    /// <summary>测试与诊断用：模拟驱动重置 / 设备丢失，触发 <see cref="GpuDevice.DeviceLost"/>（仅触发一次）。</summary>
    public void SimulateDeviceLoss() => MarkLost();

    internal void MarkLost()
    {
        if (_lost) return;
        _lost = true;
        OnDeviceLost();
    }

    public override GpuDeviceInteropInfo? GetInteropInfo()
    {
        ThrowIfDisposed();
        return _interopInfo;
    }

    internal static GpuDeviceInteropInfo BuildInteropInfo(
        IntPtr nativeDeviceHandle,
        bool hasExternalMemoryFd,
        bool hasExternalMemoryDmaBuf,
        bool hasExternalMemoryWin32,
        bool hasExternalMemoryAhb,
        bool hasExternalSemaphore,
        byte[]? deviceUuid,
        byte[]? adapterLuid)
    {
        var handles = new List<ExternalGpuHandleKind>(5);
        if (hasExternalMemoryFd) handles.Add(ExternalGpuHandleKind.VulkanOpaqueFd);
        if (hasExternalMemoryDmaBuf) handles.Add(ExternalGpuHandleKind.DmaBufFd);
        if (hasExternalMemoryWin32)
        {
            handles.Add(ExternalGpuHandleKind.DxgiNtHandle);
            handles.Add(ExternalGpuHandleKind.DxgiGlobalHandle);
        }
        if (hasExternalMemoryAhb) handles.Add(ExternalGpuHandleKind.HardwareBuffer);

        var syncs = new List<ExternalGpuSyncKind>(2);
        if (hasExternalSemaphore) syncs.Add(ExternalGpuSyncKind.ExternalSemaphore);
        syncs.Add(ExternalGpuSyncKind.ImplicitSameQueue);

        return new GpuDeviceInteropInfo(
            handles,
            syncs,
            adapterLuid is { Length: > 0 } ? adapterLuid : default,
            deviceUuid is { Length: > 0 } ? deviceUuid : default,
            nativeDeviceHandle);
    }

    internal static void ValidateExternalTextureDesc(in ExternalGpuTextureDesc desc, int maxTextureSize)
    {
        if (desc.HandleKind == ExternalGpuHandleKind.None)
            throw new GpuInteropException("External texture HandleKind cannot be None.");
        if (desc.Width <= 0 || desc.Height <= 0)
            throw new GpuInteropException($"External texture dimensions must be positive (got {desc.Width}x{desc.Height}).");
        if (desc.Width > maxTextureSize || desc.Height > maxTextureSize)
            throw new GpuInteropException($"External texture size {desc.Width}x{desc.Height} exceeds MaxTextureSize ({maxTextureSize}).");
        if (desc.MemoryOffset < 0)
            throw new GpuInteropException($"External texture MemoryOffset cannot be negative (got {desc.MemoryOffset}).");
        if (desc.MemorySize < 0)
            throw new GpuInteropException($"External texture MemorySize cannot be negative (got {desc.MemorySize}).");
        if (desc.RowPitch < 0)
            throw new GpuInteropException($"External texture RowPitch cannot be negative (got {desc.RowPitch}).");

        _ = VulkanFormats.ToGpuTextureFormat(desc.Format);

        switch (desc.HandleKind)
        {
            case ExternalGpuHandleKind.VulkanOpaqueFd:
            case ExternalGpuHandleKind.DmaBufFd:
                if (desc.Handle <= 0)
                    throw new GpuInteropException($"External texture handle for '{desc.HandleKind}' must be a valid positive file descriptor.");
                break;
            case ExternalGpuHandleKind.DxgiNtHandle:
            case ExternalGpuHandleKind.DxgiGlobalHandle:
            case ExternalGpuHandleKind.HardwareBuffer:
                if (desc.Handle == 0)
                    throw new GpuInteropException($"External texture handle for '{desc.HandleKind}' cannot be zero.");
                break;
            default:
                throw new GpuInteropException($"Vulkan backend does not support importing external texture handle kind '{desc.HandleKind}'.");
        }
    }

    public override GpuTexture ImportExternalTexture(in ExternalGpuTextureDesc desc)
    {
        ThrowIfDisposed();
        if (_lost) throw new GpuInteropException("Vulkan device has been lost.");
        ValidateExternalTextureDesc(in desc, _capabilities.MaxTextureSize);

        uint vkHandleType = desc.HandleKind switch
        {
            ExternalGpuHandleKind.VulkanOpaqueFd => _hasExternalMemoryFd
                ? VkConstants.VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT
                : throw new GpuInteropException("Vulkan device does not have VK_KHR_external_memory_fd enabled for VulkanOpaqueFd import."),
            ExternalGpuHandleKind.DmaBufFd => _hasExternalMemoryDmaBuf
                ? VkConstants.VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT
                : throw new GpuInteropException("Vulkan device does not have VK_EXT_external_memory_dma_buf enabled for DmaBufFd import."),
            ExternalGpuHandleKind.DxgiNtHandle => _hasExternalMemoryWin32
                ? VkConstants.VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_BIT
                : throw new GpuInteropException("Vulkan device does not have VK_KHR_external_memory_win32 enabled for DxgiNtHandle import."),
            ExternalGpuHandleKind.DxgiGlobalHandle => _hasExternalMemoryWin32
                ? VkConstants.VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_KMT_BIT
                : throw new GpuInteropException("Vulkan device does not have VK_KHR_external_memory_win32 enabled for DxgiGlobalHandle import."),
            ExternalGpuHandleKind.HardwareBuffer => _hasExternalMemoryAhb
                ? VkConstants.VK_EXTERNAL_MEMORY_HANDLE_TYPE_ANDROID_HARDWARE_BUFFER_BIT_ANDROID
                : throw new GpuInteropException("Vulkan device does not have VK_ANDROID_external_memory_android_hardware_buffer enabled for HardwareBuffer import."),
            _ => throw new GpuInteropException($"Vulkan backend does not support importing external texture handle kind '{desc.HandleKind}'."),
        };

        GpuTextureFormat gpuFormat = VulkanFormats.ToGpuTextureFormat(desc.Format);
        uint vkFormat = VulkanFormats.ToVkFormat(gpuFormat);
        var texDesc = new GpuTextureDesc(desc.Width, desc.Height, gpuFormat, GpuTextureUsage.Sampled);

        var extImageInfo = new VkExternalMemoryImageCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO,
            handleTypes = vkHandleType,
        };
        var imgInfo = new VkImageCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
            pNext = &extImageInfo,
            imageType = VkConstants.VK_IMAGE_TYPE_2D,
            format = vkFormat,
            extent = new VkExtent3D { width = (uint)desc.Width, height = (uint)desc.Height, depth = 1 },
            mipLevels = 1,
            arrayLayers = 1,
            samples = VkConstants.VK_SAMPLE_COUNT_1_BIT,
            tiling = VkConstants.VK_IMAGE_TILING_OPTIMAL,
            usage = VkConstants.VK_IMAGE_USAGE_SAMPLED_BIT | VkConstants.VK_IMAGE_USAGE_TRANSFER_SRC_BIT,
            sharingMode = VkConstants.VK_SHARING_MODE_EXCLUSIVE,
            initialLayout = VkConstants.VK_IMAGE_LAYOUT_UNDEFINED,
        };

        ulong image = 0;
        ulong memory = 0;
        ulong view = 0;
        int duplicatedFd = -1;
        bool fdConsumedByVulkan = false;

        try
        {
            int res = _api.CreateImage(_device, &imgInfo, null, &image);
            if (res != VkConstants.VK_SUCCESS || image == 0)
                throw new GpuInteropException($"vkCreateImage(external {desc.HandleKind}) failed (VkResult={res}).");

            VkMemoryRequirements req;
            _api.GetImageMemoryRequirements(_device, image, &req);

            uint memTypeBits = req.memoryTypeBits;
            ulong allocSize = desc.MemorySize > 0 ? (ulong)desc.MemorySize : req.size;

            var dedicated = new VkMemoryDedicatedAllocateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO,
                image = image,
            };

            if (desc.HandleKind is ExternalGpuHandleKind.VulkanOpaqueFd or ExternalGpuHandleKind.DmaBufFd)
            {
                int srcFd = checked((int)desc.Handle);
                if (desc.HandleKind == ExternalGpuHandleKind.DmaBufFd && _api.GetMemoryFdPropertiesKHR != null)
                {
                    var fdProps = new VkMemoryFdPropertiesKHR
                    {
                        sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_FD_PROPERTIES_KHR,
                    };
                    int propRes = _api.GetMemoryFdPropertiesKHR(_device, vkHandleType, srcFd, &fdProps);
                    if (propRes != VkConstants.VK_SUCCESS)
                        throw new GpuInteropException($"vkGetMemoryFdPropertiesKHR failed for {desc.HandleKind} (VkResult={propRes}).");
                    memTypeBits &= fdProps.memoryTypeBits;
                }

                uint memType = FindExternalMemoryType(memTypeBits, desc.HandleKind);
                int importFd = srcFd;
                if (!desc.OwnsHandle)
                {
                    duplicatedFd = PosixDup(srcFd);
                    if (duplicatedFd < 0)
                        throw new GpuInteropException($"Failed to duplicate external file descriptor {srcFd} for {desc.HandleKind}.");
                    importFd = duplicatedFd;
                }

                var importFdInfo = new VkImportMemoryFdInfoKHR
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR,
                    pNext = _hasDedicatedAllocation ? &dedicated : null,
                    handleType = vkHandleType,
                    fd = importFd,
                };
                var alloc = new VkMemoryAllocateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                    pNext = &importFdInfo,
                    allocationSize = allocSize,
                    memoryTypeIndex = memType,
                };
                res = _api.AllocateMemory(_device, &alloc, null, &memory);
                if (res != VkConstants.VK_SUCCESS || memory == 0)
                    throw new GpuInteropException($"vkAllocateMemory(external {desc.HandleKind}) failed (VkResult={res}).");
                fdConsumedByVulkan = true;
            }
            else if (desc.HandleKind is ExternalGpuHandleKind.DxgiNtHandle or ExternalGpuHandleKind.DxgiGlobalHandle)
            {
                if (_api.GetMemoryWin32HandlePropertiesKHR != null)
                {
                    var winProps = new VkMemoryWin32HandlePropertiesKHR
                    {
                        sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_WIN32_HANDLE_PROPERTIES_KHR,
                    };
                    int propRes = _api.GetMemoryWin32HandlePropertiesKHR(_device, vkHandleType, desc.Handle, &winProps);
                    if (propRes != VkConstants.VK_SUCCESS)
                        throw new GpuInteropException($"vkGetMemoryWin32HandlePropertiesKHR failed for {desc.HandleKind} (VkResult={propRes}).");
                    memTypeBits &= winProps.memoryTypeBits;
                }

                uint memType = FindExternalMemoryType(memTypeBits, desc.HandleKind);
                var importWinInfo = new VkImportMemoryWin32HandleInfoKHR
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_IMPORT_MEMORY_WIN32_HANDLE_INFO_KHR,
                    pNext = _hasDedicatedAllocation ? &dedicated : null,
                    handleType = vkHandleType,
                    handle = desc.Handle,
                    name = null,
                };
                var alloc = new VkMemoryAllocateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                    pNext = &importWinInfo,
                    allocationSize = allocSize,
                    memoryTypeIndex = memType,
                };
                res = _api.AllocateMemory(_device, &alloc, null, &memory);
                if (res != VkConstants.VK_SUCCESS || memory == 0)
                    throw new GpuInteropException($"vkAllocateMemory(external {desc.HandleKind}) failed (VkResult={res}).");
            }
            else
            {
                if (_api.GetAndroidHardwareBufferPropertiesANDROID != null)
                {
                    var ahbProps = new VkAndroidHardwareBufferPropertiesANDROID
                    {
                        sType = VkConstants.VK_STRUCTURE_TYPE_ANDROID_HARDWARE_BUFFER_PROPERTIES_ANDROID,
                    };
                    int propRes = _api.GetAndroidHardwareBufferPropertiesANDROID(_device, desc.Handle, &ahbProps);
                    if (propRes != VkConstants.VK_SUCCESS)
                        throw new GpuInteropException($"vkGetAndroidHardwareBufferPropertiesANDROID failed (VkResult={propRes}).");
                    memTypeBits &= ahbProps.memoryTypeBits;
                    if (desc.MemorySize == 0 && ahbProps.allocationSize > 0)
                        allocSize = ahbProps.allocationSize;
                }

                uint memType = FindExternalMemoryType(memTypeBits, desc.HandleKind);
                var importAhbInfo = new VkImportAndroidHardwareBufferInfoANDROID
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_IMPORT_ANDROID_HARDWARE_BUFFER_INFO_ANDROID,
                    pNext = _hasDedicatedAllocation ? &dedicated : null,
                    buffer = desc.Handle,
                };
                var alloc = new VkMemoryAllocateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                    pNext = &importAhbInfo,
                    allocationSize = allocSize,
                    memoryTypeIndex = memType,
                };
                res = _api.AllocateMemory(_device, &alloc, null, &memory);
                if (res != VkConstants.VK_SUCCESS || memory == 0)
                    throw new GpuInteropException($"vkAllocateMemory(external {desc.HandleKind}) failed (VkResult={res}).");
            }

            res = _api.BindImageMemory(_device, image, memory, (ulong)desc.MemoryOffset);
            if (res != VkConstants.VK_SUCCESS)
                throw new GpuInteropException($"vkBindImageMemory(external {desc.HandleKind}) failed (VkResult={res}).");

            view = CreateImageView(image, vkFormat);
            var tex = new VulkanTexture(this, texDesc, image, memory, view, ownsImage: true, VkConstants.VK_IMAGE_LAYOUT_GENERAL);
            MarkTextureDirtyForShaderRead(tex);
            return tex;
        }
        catch (GpuInteropException)
        {
            if (!fdConsumedByVulkan && duplicatedFd >= 0) PosixClose(duplicatedFd);
            if (view != 0) _api.DestroyImageView(_device, view, null);
            if (memory != 0) _api.FreeMemory(_device, memory, null);
            if (image != 0) _api.DestroyImage(_device, image, null);
            throw;
        }
        catch (Exception ex)
        {
            if (!fdConsumedByVulkan && duplicatedFd >= 0) PosixClose(duplicatedFd);
            if (view != 0) _api.DestroyImageView(_device, view, null);
            if (memory != 0) _api.FreeMemory(_device, memory, null);
            if (image != 0) _api.DestroyImage(_device, image, null);
            throw new GpuInteropException($"Failed to import external Vulkan texture ({desc.HandleKind}): {ex.Message}", ex);
        }
    }

    uint FindExternalMemoryType(uint memoryTypeBits, ExternalGpuHandleKind kind)
    {
        if (TryFindMemoryType(memoryTypeBits, VkConstants.VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, out uint idx))
            return idx;
        if (TryFindMemoryType(memoryTypeBits, 0, out idx))
            return idx;
        throw new GpuInteropException($"No compatible Vulkan memory type found for external handle kind '{kind}' (bits=0x{memoryTypeBits:X}).");
    }

    [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
    static extern int PosixDup(int fd);

    [DllImport("libc", EntryPoint = "close")]
    static extern int PosixClose(int fd);

    public override GpuTexture CreateTexture(in GpuTextureDesc desc)
    {
        ThrowIfDisposed();
        if (desc.Width <= 0 || desc.Height <= 0)
            throw new ArgumentOutOfRangeException(nameof(desc), "Texture dimensions must be positive.");
        if (desc.Width > _capabilities.MaxTextureSize || desc.Height > _capabilities.MaxTextureSize)
            throw new GpuException($"Texture size {desc.Width}x{desc.Height} exceeds MaxTextureSize ({_capabilities.MaxTextureSize}).");

        var tex = CreateTextureCore(desc);
        if ((desc.Usage & GpuTextureUsage.Sampled) != 0)
            _uninitializedTextures.Add(tex);
        return tex;
    }

    VulkanTexture CreateTextureCore(in GpuTextureDesc desc)
    {
        uint vkFormat = VulkanFormats.ToVkFormat(desc.Format);
        uint usage = VkConstants.VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VkConstants.VK_IMAGE_USAGE_TRANSFER_DST_BIT;
        if ((desc.Usage & GpuTextureUsage.Sampled) != 0) usage |= VkConstants.VK_IMAGE_USAGE_SAMPLED_BIT;
        if ((desc.Usage & GpuTextureUsage.RenderTarget) != 0) usage |= VkConstants.VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT;

        var imgInfo = new VkImageCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO,
            imageType = VkConstants.VK_IMAGE_TYPE_2D,
            format = vkFormat,
            extent = new VkExtent3D { width = (uint)desc.Width, height = (uint)desc.Height, depth = 1 },
            mipLevels = 1,
            arrayLayers = 1,
            samples = VkConstants.VK_SAMPLE_COUNT_1_BIT,
            tiling = VkConstants.VK_IMAGE_TILING_OPTIMAL,
            usage = usage,
            sharingMode = VkConstants.VK_SHARING_MODE_EXCLUSIVE,
            initialLayout = VkConstants.VK_IMAGE_LAYOUT_UNDEFINED,
        };
        ulong image = 0;
        VulkanFormats.Check(_api.CreateImage(_device, &imgInfo, null, &image), "vkCreateImage", this);

        ulong memory = 0;
        ulong view = 0;
        try
        {
            VkMemoryRequirements req;
            _api.GetImageMemoryRequirements(_device, image, &req);
            uint memType = FindMemoryType(req.memoryTypeBits, VkConstants.VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT, fallbackAny: true);
            var alloc = new VkMemoryAllocateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                allocationSize = req.size,
                memoryTypeIndex = memType,
            };
            VulkanFormats.Check(_api.AllocateMemory(_device, &alloc, null, &memory), "vkAllocateMemory(image)", this);
            VulkanFormats.Check(_api.BindImageMemory(_device, image, memory, 0), "vkBindImageMemory", this);

            view = CreateImageView(image, vkFormat);
            return new VulkanTexture(this, desc, image, memory, view, ownsImage: true, VkConstants.VK_IMAGE_LAYOUT_UNDEFINED);
        }
        catch
        {
            if (view != 0) _api.DestroyImageView(_device, view, null);
            if (memory != 0) _api.FreeMemory(_device, memory, null);
            if (image != 0) _api.DestroyImage(_device, image, null);
            throw;
        }
    }

    internal ulong CreateImageView(ulong image, uint vkFormat)
    {
        var viewInfo = new VkImageViewCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO,
            image = image,
            viewType = VkConstants.VK_IMAGE_VIEW_TYPE_2D,
            format = vkFormat,
            components = new VkComponentMapping
            {
                r = VkConstants.VK_COMPONENT_SWIZZLE_IDENTITY,
                g = VkConstants.VK_COMPONENT_SWIZZLE_IDENTITY,
                b = VkConstants.VK_COMPONENT_SWIZZLE_IDENTITY,
                a = VkConstants.VK_COMPONENT_SWIZZLE_IDENTITY,
            },
            subresourceRange = new VkImageSubresourceRange
            {
                aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT,
                baseMipLevel = 0,
                levelCount = 1,
                baseArrayLayer = 0,
                layerCount = 1,
            },
        };
        ulong view = 0;
        VulkanFormats.Check(_api.CreateImageView(_device, &viewInfo, null, &view), "vkCreateImageView", this);
        return view;
    }

    void InitializeDummyTexture(VulkanTexture tex)
    {
        var slot = Slots[0];
        slot.WaitAndReset();
        var beginInfo = new VkCommandBufferBeginInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO,
            flags = VkConstants.VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT,
        };
        VulkanFormats.Check(_api.BeginCommandBuffer(slot.CommandBuffer, &beginInfo), "vkBeginCommandBuffer(init)", this);

        // Transition UNDEFINED -> TRANSFER_DST, copy 4 zero bytes, then -> SHADER_READ_ONLY
        var b1 = MakeBarrier(tex.Image, VkConstants.VK_IMAGE_LAYOUT_UNDEFINED, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 0, VkConstants.VK_ACCESS_TRANSFER_WRITE_BIT);
        _api.CmdPipelineBarrier(slot.CommandBuffer, VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT, VkConstants.VK_PIPELINE_STAGE_TRANSFER_BIT, 0, 0, null, 0, null, 1, &b1);

        var copy = new VkBufferImageCopy
        {
            bufferOffset = 0,
            imageSubresource = new VkImageSubresourceLayers { aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT, mipLevel = 0, baseArrayLayer = 0, layerCount = 1 },
            imageExtent = new VkExtent3D { width = 1, height = 1, depth = 1 },
        };
        _api.CmdCopyBufferToImage(slot.CommandBuffer, _dummyBuffer.Buffer, tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &copy);

        var b2 = MakeBarrier(tex.Image, VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, VkConstants.VK_ACCESS_TRANSFER_WRITE_BIT, VkConstants.VK_ACCESS_SHADER_READ_BIT);
        _api.CmdPipelineBarrier(slot.CommandBuffer, VkConstants.VK_PIPELINE_STAGE_TRANSFER_BIT, VkConstants.VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT, 0, 0, null, 0, null, 1, &b2);

        VulkanFormats.Check(_api.EndCommandBuffer(slot.CommandBuffer), "vkEndCommandBuffer(init)", this);

        IntPtr cb = slot.CommandBuffer;
        var submitInfo = new VkSubmitInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_SUBMIT_INFO,
            commandBufferCount = 1,
            pCommandBuffers = &cb,
        };
        ulong fence = slot.Fence;
        VulkanFormats.Check(_api.ResetFences(_device, 1, &fence), "vkResetFences(init)", this);
        VulkanFormats.Check(_api.QueueSubmit(_queue, 1, &submitInfo, fence), "vkQueueSubmit(init)", this);
        VulkanFormats.Check(_api.WaitForFences(_device, 1, &fence, VkConstants.VK_TRUE, ulong.MaxValue), "vkWaitForFences(init)", this);
        tex.CurrentLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
    }

    public override GpuSwapchain CreateSwapchain(NativeSurface surface)
    {
        ThrowIfDisposed();
        if (surface is null) throw new ArgumentNullException(nameof(surface));
        if (!_supportsSwapchain || _api.CreateSwapchainKHR == null)
            throw new NotSupportedException("The Vulkan device does not support VK_KHR_swapchain.");
        return VulkanSwapchain.Create(this, surface);
    }

    // 多窗口共享帧槽，下一次录制可能仍在等待另一条交换链的提交。
    internal bool CanBeginCommands => Slots[_nextSlot].ActiveSubmission is not { IsCompleted: false };

    public override GpuCommandList BeginCommands()
    {
        ThrowIfDisposed();
        if (_lost) throw new GpuException("Vulkan device has been lost.");
        int slotIndex = _nextSlot;
        _nextSlot = (_nextSlot + 1) % MaxFramesInFlight;
        var slot = Slots[slotIndex];
        slot.WaitAndReset();
        _recordingSlot = slotIndex;
        try
        {
            return new VulkanCommandList(this, slot, slotIndex);
        }
        catch
        {
            _recordingSlot = -1;
            throw;
        }
    }

    public override void WaitIdle()
    {
        ThrowIfDisposed();
        int res = _api.DeviceWaitIdle(_device);
        if (!_lost)
            VulkanFormats.Check(res, "vkDeviceWaitIdle", this);
        for (int i = 0; i < Slots.Length; i++)
            if (i != _recordingSlot) Slots[i].FlushDeferredDeletes();
    }

    public override void TrimMemory(bool aggressive = false)
    {
        if (_disposed || _lost) return;
        if (aggressive)
        {
            WaitIdle();
            for (int i = 0; i < Slots.Length; i++)
                if (i != _recordingSlot) Slots[i].Trim(aggressive: true);

            for (int i = 0; i < _readbackPool.Count; i++)
            {
                var r = _readbackPool[i];
                if (r.Memory != 0) _api.UnmapMemory(_device, r.Memory);
                DestroyResourceNow(0, 0, 0, r.Buffer, r.Memory);
            }
            _readbackPool.Clear();
            SavePipelineCache();
        }
        else
        {
            for (int i = 0; i < Slots.Length; i++)
                if (i != _recordingSlot) Slots[i].Trim(aggressive: false);
        }
    }

    // ---------------------------------------------------------------- Surface creation helper

    internal static bool TryCreateVkSurface(VulkanInstanceApi api, NativeSurface surface, out ulong vkSurface, out IntPtr nativeWindowHandle)
    {
        vkSurface = 0;
        nativeWindowHandle = IntPtr.Zero;

        if (surface.GetFeature<IOhosWindowSurface>() is { } ohos)
        {
            nativeWindowHandle = ohos.OhNativeWindow;
            if (nativeWindowHandle == IntPtr.Zero || api.CreateSurfaceOHOS == null) return false;
            var info = new VkSurfaceCreateInfoOHOS
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_SURFACE_CREATE_INFO_OHOS,
                window = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateSurfaceOHOS(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        if (surface.GetFeature<IAndroidWindowSurface>() is { } android)
        {
            nativeWindowHandle = android.ANativeWindow;
            if (nativeWindowHandle == IntPtr.Zero || api.CreateAndroidSurfaceKHR == null) return false;
            var info = new VkAndroidSurfaceCreateInfoKHR
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR,
                window = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateAndroidSurfaceKHR(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        if (surface.GetFeature<IWin32WindowSurface>() is { } win32)
        {
            nativeWindowHandle = win32.Hwnd;
            if (nativeWindowHandle == IntPtr.Zero || api.CreateWin32SurfaceKHR == null) return false;
            var info = new VkWin32SurfaceCreateInfoKHR
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR,
                hinstance = VulkanLibraryLoader.GetWin32ModuleHandle(),
                hwnd = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateWin32SurfaceKHR(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        if (surface.GetFeature<IX11WindowSurface>() is { } x11)
        {
            nativeWindowHandle = x11.Window;
            if (x11.Display == IntPtr.Zero || nativeWindowHandle == IntPtr.Zero || api.CreateXlibSurfaceKHR == null) return false;
            var info = new VkXlibSurfaceCreateInfoKHR
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR,
                dpy = x11.Display,
                window = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateXlibSurfaceKHR(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        if (surface.GetFeature<IWlEglSurface>() is { } wayland)
        {
            nativeWindowHandle = wayland.WlSurface;
            if (wayland.WlDisplay == IntPtr.Zero || nativeWindowHandle == IntPtr.Zero || api.CreateWaylandSurfaceKHR == null) return false;
            var info = new VkWaylandSurfaceCreateInfoKHR
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR,
                display = wayland.WlDisplay,
                surface = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateWaylandSurfaceKHR(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        if (surface.GetFeature<IMetalLayerSurface>() is { } metal)
        {
            nativeWindowHandle = metal.MetalLayer;
            if (nativeWindowHandle == IntPtr.Zero || api.CreateMetalSurfaceEXT == null) return false;
            var info = new VkMetalSurfaceCreateInfoEXT
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_METAL_SURFACE_CREATE_INFO_EXT,
                pLayer = nativeWindowHandle,
            };
            ulong s = 0;
            if (api.CreateMetalSurfaceEXT(api.Instance, &info, null, &s) == VkConstants.VK_SUCCESS && s != 0)
            {
                vkSurface = s;
                return true;
            }
            return false;
        }
        return false;
    }

    internal static bool HasSupportedSurfaceFeature(NativeSurface surface, out IntPtr nativeWindowHandle)
    {
        if (surface.GetFeature<IOhosWindowSurface>() is { } ohos) { nativeWindowHandle = ohos.OhNativeWindow; return true; }
        if (surface.GetFeature<IAndroidWindowSurface>() is { } android) { nativeWindowHandle = android.ANativeWindow; return true; }
        if (surface.GetFeature<IWin32WindowSurface>() is { } win32) { nativeWindowHandle = win32.Hwnd; return true; }
        if (surface.GetFeature<IX11WindowSurface>() is { } x11) { nativeWindowHandle = x11.Window; return true; }
        if (surface.GetFeature<IWlEglSurface>() is { } wl) { nativeWindowHandle = wl.WlSurface; return true; }
        if (surface.GetFeature<IMetalLayerSurface>() is { } metal) { nativeWindowHandle = metal.MetalLayer; return true; }
        nativeWindowHandle = IntPtr.Zero;
        return false;
    }

    // ---------------------------------------------------------------- Internal resource & cache helpers

    internal VulkanUploadBuffer CreateUploadBuffer(int size)
    {
        var bufInfo = new VkBufferCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
            size = (ulong)size,
            usage = VkConstants.VK_BUFFER_USAGE_STORAGE_BUFFER_BIT | VkConstants.VK_BUFFER_USAGE_TRANSFER_SRC_BIT | VkConstants.VK_BUFFER_USAGE_TRANSFER_DST_BIT,
            sharingMode = VkConstants.VK_SHARING_MODE_EXCLUSIVE,
        };
        ulong buffer = 0;
        VulkanFormats.Check(_api.CreateBuffer(_device, &bufInfo, null, &buffer), "vkCreateBuffer(upload)", this);

        ulong memory = 0;
        void* mapped = null;
        try
        {
            VkMemoryRequirements req;
            _api.GetBufferMemoryRequirements(_device, buffer, &req);
            uint memType = FindMemoryType(
                req.memoryTypeBits,
                VkConstants.VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VkConstants.VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                fallbackAny: false);
            var alloc = new VkMemoryAllocateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                allocationSize = req.size,
                memoryTypeIndex = memType,
            };
            VulkanFormats.Check(_api.AllocateMemory(_device, &alloc, null, &memory), "vkAllocateMemory(upload)", this);
            VulkanFormats.Check(_api.BindBufferMemory(_device, buffer, memory, 0), "vkBindBufferMemory(upload)", this);
            VulkanFormats.Check(_api.MapMemory(_device, memory, 0, VkConstants.VK_WHOLE_SIZE, 0, &mapped), "vkMapMemory(upload)", this);
            return new VulkanUploadBuffer(this, buffer, memory, mapped, size);
        }
        catch
        {
            if (mapped != null && memory != 0) _api.UnmapMemory(_device, memory);
            if (memory != 0) _api.FreeMemory(_device, memory, null);
            if (buffer != 0) _api.DestroyBuffer(_device, buffer, null);
            throw;
        }
    }

    internal VulkanReadback CreateReadbackBuffer(PixelSize size, GpuTextureFormat format)
    {
        int byteCount = Math.Max(4, size.Width * size.Height * GpuTexture.BytesPerPixel(format));

        // 优先从池中复用大小合适的暂存缓冲（避免高频回读反复触发 vkAllocateMemory 内核分配）
        for (int i = _readbackPool.Count - 1; i >= 0; i--)
        {
            var entry = _readbackPool[i];
            if (entry.Capacity >= byteCount && entry.Capacity <= byteCount * 2)
            {
                _readbackPool.RemoveAt(i);
                return new VulkanReadback(this, size, format, entry.Buffer, entry.Memory, entry.Mapped, entry.Capacity);
            }
        }

        int capacity = NextPowerOfTwo(Math.Max(4096, byteCount));
        var bufInfo = new VkBufferCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO,
            size = (ulong)capacity,
            usage = VkConstants.VK_BUFFER_USAGE_TRANSFER_DST_BIT,
            sharingMode = VkConstants.VK_SHARING_MODE_EXCLUSIVE,
        };
        ulong buffer = 0;
        VulkanFormats.Check(_api.CreateBuffer(_device, &bufInfo, null, &buffer), "vkCreateBuffer(readback)", this);

        ulong memory = 0;
        void* mapped = null;
        try
        {
            VkMemoryRequirements req;
            _api.GetBufferMemoryRequirements(_device, buffer, &req);
            uint preferred = VkConstants.VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT
                | VkConstants.VK_MEMORY_PROPERTY_HOST_COHERENT_BIT
                | VkConstants.VK_MEMORY_PROPERTY_HOST_CACHED_BIT;
            uint memType;
            if (!TryFindMemoryType(req.memoryTypeBits, preferred, out memType))
                memType = FindMemoryType(
                    req.memoryTypeBits,
                    VkConstants.VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | VkConstants.VK_MEMORY_PROPERTY_HOST_COHERENT_BIT,
                    fallbackAny: false);

            var alloc = new VkMemoryAllocateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO,
                allocationSize = req.size,
                memoryTypeIndex = memType,
            };
            VulkanFormats.Check(_api.AllocateMemory(_device, &alloc, null, &memory), "vkAllocateMemory(readback)", this);
            VulkanFormats.Check(_api.BindBufferMemory(_device, buffer, memory, 0), "vkBindBufferMemory(readback)", this);
            VulkanFormats.Check(_api.MapMemory(_device, memory, 0, VkConstants.VK_WHOLE_SIZE, 0, &mapped), "vkMapMemory(readback)", this);
            return new VulkanReadback(this, size, format, buffer, memory, mapped, capacity);
        }
        catch
        {
            if (mapped != null && memory != 0) _api.UnmapMemory(_device, memory);
            if (memory != 0) _api.FreeMemory(_device, memory, null);
            if (buffer != 0) _api.DestroyBuffer(_device, buffer, null);
            throw;
        }
    }

    internal bool TryRecycleReadbackBuffer(ulong buffer, ulong memory, void* mapped, int capacity)
    {
        if (_disposed || _readbackPool.Count >= MaxPooledReadbackBuffers || capacity > 32 * 1024 * 1024)
            return false;
        _readbackPool.Add(new PooledReadbackBuffer(buffer, memory, mapped, capacity));
        return true;
    }

    internal ulong GetOrCreateRenderPass(GpuTextureFormat format, GpuLoadAction load)
    {
        var key = (format, load);
        if (_renderPasses.TryGetValue(key, out ulong existing)) return existing;

        var attachment = new VkAttachmentDescription
        {
            format = VulkanFormats.ToVkFormat(format),
            samples = VkConstants.VK_SAMPLE_COUNT_1_BIT,
            loadOp = VulkanFormats.ToVkLoadOp(load),
            storeOp = VkConstants.VK_ATTACHMENT_STORE_OP_STORE,
            stencilLoadOp = VkConstants.VK_ATTACHMENT_LOAD_OP_DONT_CARE,
            stencilStoreOp = VkConstants.VK_ATTACHMENT_STORE_OP_DONT_CARE,
            initialLayout = VkConstants.VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
            finalLayout = VkConstants.VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        };
        var colorRef = new VkAttachmentReference
        {
            attachment = 0,
            layout = VkConstants.VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
        };
        var subpass = new VkSubpassDescription
        {
            pipelineBindPoint = VkConstants.VK_PIPELINE_BIND_POINT_GRAPHICS,
            colorAttachmentCount = 1,
            pColorAttachments = &colorRef,
        };
        var dependency = new VkSubpassDependency
        {
            srcSubpass = VkConstants.VK_SUBPASS_EXTERNAL,
            dstSubpass = 0,
            srcStageMask = VkConstants.VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
            dstStageMask = VkConstants.VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT,
            srcAccessMask = 0,
            dstAccessMask = VkConstants.VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VkConstants.VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT,
        };
        var info = new VkRenderPassCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO,
            attachmentCount = 1,
            pAttachments = &attachment,
            subpassCount = 1,
            pSubpasses = &subpass,
            dependencyCount = 1,
            pDependencies = &dependency,
        };
        ulong rp = 0;
        VulkanFormats.Check(_api.CreateRenderPass(_device, &info, null, &rp), "vkCreateRenderPass", this);
        _renderPasses[key] = rp;
        return rp;
    }

    internal ulong GetOrCreatePipeline(GpuPipelineKind kind, GpuBlendState blend, GpuTextureFormat format)
    {
        if (kind == GpuPipelineKind.QuadGlass) kind = GpuPipelineKind.QuadFilter;
        var key = (kind, blend, format);
        if (_pipelines.TryGetValue(key, out ulong existing)) return existing;

        ulong vertModule = kind switch
        {
            GpuPipelineKind.PerspectiveQuad => _perspectiveVertShader,
            GpuPipelineKind.TriangleMesh => _triangleMeshVertShader,
            _ => _vertShader,
        };
        ulong fragModule = kind switch
        {
            GpuPipelineKind.Quad => _fragShader,
            GpuPipelineKind.QuadFast => _fragFastShader,
            GpuPipelineKind.QuadFilter => _fragFilterShader,
            GpuPipelineKind.PerspectiveQuad => _perspectiveFragShader,
            GpuPipelineKind.TriangleMesh => _triangleMeshFragShader,
            _ => _fragShader,
        };

        fixed (byte* pMain = s_mainEntryName)
        {
            var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new VkPipelineShaderStageCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                stage = VkConstants.VK_SHADER_STAGE_VERTEX_BIT,
                module = vertModule,
                pName = pMain,
            };
            stages[1] = new VkPipelineShaderStageCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO,
                stage = VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
                module = fragModule,
                pName = pMain,
            };

            var vertexInput = new VkPipelineVertexInputStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO,
            };
            var inputAssembly = new VkPipelineInputAssemblyStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO,
                topology = VkConstants.VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP,
                primitiveRestartEnable = VkConstants.VK_FALSE,
            };
            var viewportState = new VkPipelineViewportStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO,
                viewportCount = 1,
                scissorCount = 1,
            };
            var raster = new VkPipelineRasterizationStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO,
                polygonMode = VkConstants.VK_POLYGON_MODE_FILL,
                cullMode = VkConstants.VK_CULL_MODE_NONE,
                frontFace = VkConstants.VK_FRONT_FACE_CLOCKWISE,
                lineWidth = 1.0f,
            };
            var multisample = new VkPipelineMultisampleStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO,
                rasterizationSamples = VkConstants.VK_SAMPLE_COUNT_1_BIT,
            };
            var blendAttachment = VulkanFormats.ToBlendAttachment(blend);
            var blendState = new VkPipelineColorBlendStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO,
                attachmentCount = 1,
                pAttachments = &blendAttachment,
            };
            var dynStates = stackalloc uint[2];
            dynStates[0] = VkConstants.VK_DYNAMIC_STATE_VIEWPORT;
            dynStates[1] = VkConstants.VK_DYNAMIC_STATE_SCISSOR;
            var dynamicState = new VkPipelineDynamicStateCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO,
                dynamicStateCount = 2,
                pDynamicStates = dynStates,
            };

            var gpInfo = new VkGraphicsPipelineCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO,
                stageCount = 2,
                pStages = stages,
                pVertexInputState = &vertexInput,
                pInputAssemblyState = &inputAssembly,
                pViewportState = &viewportState,
                pRasterizationState = &raster,
                pMultisampleState = &multisample,
                pColorBlendState = &blendState,
                pDynamicState = &dynamicState,
                layout = _pipelineLayout,
                renderPass = GetOrCreateRenderPass(format, GpuLoadAction.Clear),
                subpass = 0,
                basePipelineIndex = -1,
            };

            ulong pipeline = 0;
            VulkanFormats.Check(_api.CreateGraphicsPipelines(_device, _pipelineCache, 1, &gpInfo, null, &pipeline), "vkCreateGraphicsPipelines", this);
            _pipelines[key] = pipeline;
            _pipelineCacheDirty = true;
            return pipeline;
        }
    }

    const int MaxPipelineCacheBytes = 16 * 1024 * 1024;
    static readonly ulong s_spirvFingerprint = ComputeSpirvFingerprint();

    static IntPtr GetOptionalDeviceProc(VulkanInstanceApi instanceApi, IntPtr device, string name)
    {
        byte* buf = stackalloc byte[128];
        int len = Math.Min(name.Length, 127);
        for (int i = 0; i < len; i++) buf[i] = (byte)name[i];
        buf[len] = 0;
        return instanceApi.GetDeviceProcAddr(device, buf);
    }

    static ulong ComputeSpirvFingerprint()
    {
        ulong h = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        uint[][] modules =
        {
            VulkanShaders.QuadVertexSpv,
            VulkanShaders.QuadFragmentSpv,
            VulkanShaders.QuadFastFragmentSpv,
            VulkanShaders.QuadFilterFragmentSpv,
            VulkanShaders.PerspectiveQuadVertexSpv,
            VulkanShaders.PerspectiveQuadFragmentSpv,
            VulkanShaders.TriangleMeshVertexSpv,
            VulkanShaders.TriangleMeshFragmentSpv,
        };
        for (int m = 0; m < modules.Length; m++)
        {
            var words = modules[m];
            h ^= (uint)words.Length;
            h *= prime;
            for (int i = 0; i < words.Length; i++)
            {
                h ^= words[i];
                h *= prime;
            }
        }
        return h;
    }

    static string? BuildPipelineCachePath(VkPhysicalDeviceProperties* props)
    {
        try
        {
            string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(baseDir))
                baseDir = Path.GetTempPath();
            if (string.IsNullOrEmpty(baseDir)) return null;

            ulong h1 = 14695981039346656037UL;
            ulong h2 = s_spirvFingerprint;
            const ulong prime1 = 1099511628211UL;
            const ulong prime2 = 0x100000001B3UL;

            static void Mix(ref ulong a, ref ulong b, uint v)
            {
                a ^= v;
                a *= prime1;
                b ^= v ^ 0x9E3779B9u;
                b *= prime2;
            }

            Mix(ref h1, ref h2, props->vendorID);
            Mix(ref h1, ref h2, props->deviceID);
            Mix(ref h1, ref h2, props->driverVersion);
            for (int i = 0; i < (int)VkConstants.VK_UUID_SIZE; i++)
                Mix(ref h1, ref h2, props->pipelineCacheUUID[i]);
            Mix(ref h1, ref h2, (uint)s_spirvFingerprint);
            Mix(ref h1, ref h2, (uint)(s_spirvFingerprint >> 32));

            string fileName = "vkpc-"
                + h1.ToString("x16", System.Globalization.CultureInfo.InvariantCulture)
                + h2.ToString("x16", System.Globalization.CultureInfo.InvariantCulture)
                + ".bin";
            return Path.Combine(baseDir, "AwAUI", "vulkan-pipeline-cache", fileName);
        }
        catch
        {
            return null;
        }
    }

    ulong CreatePipelineCache()
    {
        byte[]? initialData = null;
        if (_pipelineCachePath is not null)
        {
            try
            {
                if (File.Exists(_pipelineCachePath))
                {
                    var fi = new FileInfo(_pipelineCachePath);
                    if (fi.Length > 0 && fi.Length <= MaxPipelineCacheBytes)
                        initialData = File.ReadAllBytes(_pipelineCachePath);
                }
            }
            catch
            {
                initialData = null;
            }
        }

        ulong cache = 0;
        if (initialData is { Length: > 0 })
        {
            fixed (byte* pData = initialData)
            {
                var info = new VkPipelineCacheCreateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO,
                    initialDataSize = (UIntPtr)initialData.Length,
                    pInitialData = pData,
                };
                if (_api.CreatePipelineCache(_device, &info, null, &cache) == VkConstants.VK_SUCCESS && cache != 0)
                    return cache;
            }
            // 驱动拒绝旧缓存数据时清理坏文件并退回空缓存
            try { if (_pipelineCachePath is not null && File.Exists(_pipelineCachePath)) File.Delete(_pipelineCachePath); }
            catch { /* 忽略清理失败 */ }
        }

        var emptyInfo = new VkPipelineCacheCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO,
        };
        return _api.CreatePipelineCache(_device, &emptyInfo, null, &cache) == VkConstants.VK_SUCCESS ? cache : 0;
    }

    void SavePipelineCache()
    {
        if (_pipelineCache == 0 || !_pipelineCacheDirty || _getPipelineCacheData == null
            || _pipelineCachePath is null || _lost || _device == IntPtr.Zero)
            return;

        try
        {
            UIntPtr dataSize = UIntPtr.Zero;
            if (_getPipelineCacheData(_device, _pipelineCache, &dataSize, null) != VkConstants.VK_SUCCESS)
                return;
            ulong byteCount = dataSize.ToUInt64();
            if (byteCount == 0 || byteCount > MaxPipelineCacheBytes)
                return;

            int len = (int)byteCount;
            byte[] buf = ArrayPool<byte>.Shared.Rent(len);
            try
            {
                UIntPtr written = (UIntPtr)len;
                fixed (byte* pBuf = buf)
                {
                    if (_getPipelineCacheData(_device, _pipelineCache, &written, pBuf) != VkConstants.VK_SUCCESS)
                        return;
                }
                int actual = (int)Math.Min(written.ToUInt64(), (ulong)len);
                if (actual <= 0) return;

                string? dir = Path.GetDirectoryName(_pipelineCachePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                string tmpPath = _pipelineCachePath + ".tmp." + Guid.NewGuid().ToString("N");
                try
                {
                    using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        fs.Write(buf, 0, actual);
                    if (File.Exists(_pipelineCachePath)) File.Delete(_pipelineCachePath);
                    File.Move(tmpPath, _pipelineCachePath);
                    _pipelineCacheDirty = false;
                }
                catch
                {
                    try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
                    catch { /* ignore */ }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
            }
        }
        catch
        {
            // 磁盘持久化失败绝不影响渲染或设备释放
        }
    }

    ulong CreateDescriptorSetLayout(ulong immutableSampler)
    {
        var bindings = stackalloc VkDescriptorSetLayoutBinding[6];
        bindings[0] = new VkDescriptorSetLayoutBinding
        {
            binding = 0,
            descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            descriptorCount = 1,
            stageFlags = VkConstants.VK_SHADER_STAGE_VERTEX_BIT | VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
        };
        bindings[1] = new VkDescriptorSetLayoutBinding
        {
            binding = 1,
            descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
            descriptorCount = 1,
            stageFlags = VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
        };
        for (uint i = 0; i < 4; i++)
        {
            bindings[2 + i] = new VkDescriptorSetLayoutBinding
            {
                binding = 2 + i,
                descriptorType = VkConstants.VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                descriptorCount = 1,
                stageFlags = VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
                pImmutableSamplers = &immutableSampler,
            };
        }
        var info = new VkDescriptorSetLayoutCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO,
            bindingCount = 6,
            pBindings = bindings,
        };
        ulong layout = 0;
        VulkanFormats.Check(_api.CreateDescriptorSetLayout(_device, &info, null, &layout), "vkCreateDescriptorSetLayout", this);
        return layout;
    }

    ulong CreatePipelineLayout(ulong setLayout)
    {
        var pushRange = new VkPushConstantRange
        {
            stageFlags = VkConstants.VK_SHADER_STAGE_VERTEX_BIT | VkConstants.VK_SHADER_STAGE_FRAGMENT_BIT,
            offset = 0,
            size = PushConstantSize,
        };
        var info = new VkPipelineLayoutCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO,
            setLayoutCount = 1,
            pSetLayouts = &setLayout,
            pushConstantRangeCount = 1,
            pPushConstantRanges = &pushRange,
        };
        ulong layout = 0;
        VulkanFormats.Check(_api.CreatePipelineLayout(_device, &info, null, &layout), "vkCreatePipelineLayout", this);
        return layout;
    }

    ulong CreateLinearSampler()
    {
        var info = new VkSamplerCreateInfo
        {
            sType = VkConstants.VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO,
            magFilter = VkConstants.VK_FILTER_LINEAR,
            minFilter = VkConstants.VK_FILTER_LINEAR,
            mipmapMode = VkConstants.VK_SAMPLER_MIPMAP_MODE_NEAREST,
            addressModeU = VkConstants.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
            addressModeV = VkConstants.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
            addressModeW = VkConstants.VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE,
            maxAnisotropy = 1.0f,
            borderColor = VkConstants.VK_BORDER_COLOR_FLOAT_TRANSPARENT_BLACK,
        };
        ulong sampler = 0;
        VulkanFormats.Check(_api.CreateSampler(_device, &info, null, &sampler), "vkCreateSampler", this);
        return sampler;
    }

    ulong CreateShaderModule(uint[] spvWords)
    {
        fixed (uint* pCode = spvWords)
        {
            var info = new VkShaderModuleCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO,
                codeSize = (UIntPtr)(spvWords.Length * sizeof(uint)),
                pCode = pCode,
            };
            ulong module = 0;
            VulkanFormats.Check(_api.CreateShaderModule(_device, &info, null, &module), "vkCreateShaderModule", this);
            return module;
        }
    }

    bool TryFindMemoryType(uint typeFilter, uint requiredProperties, out uint index)
    {
        for (uint i = 0; i < _memoryProperties.memoryTypeCount; i++)
        {
            if ((typeFilter & (1u << (int)i)) != 0
                && (_memoryProperties.GetMemoryTypePropertyFlags((int)i) & requiredProperties) == requiredProperties)
            {
                index = i;
                return true;
            }
        }
        index = 0;
        return false;
    }

    uint FindMemoryType(uint typeFilter, uint requiredProperties, bool fallbackAny)
    {
        if (TryFindMemoryType(typeFilter, requiredProperties, out uint idx)) return idx;
        if (fallbackAny && TryFindMemoryType(typeFilter, 0, out idx)) return idx;
        throw new GpuException($"Failed to find compatible Vulkan memory type (bits=0x{typeFilter:X}, props=0x{requiredProperties:X}).");
    }

    // ---------------------------------------------------------------- Layout tracking & deferred deletion

    internal void MarkTextureDirtyForShaderRead(VulkanTexture tex)
    {
        _uninitializedTextures.Remove(tex);
        if ((tex.Usage & GpuTextureUsage.Sampled) != 0 && !tex.IsDisposed)
            _dirtySampledTextures.Add(tex);
    }

    internal void MarkTextureInitialized(VulkanTexture tex) => _uninitializedTextures.Remove(tex);

    internal void UntrackTexture(VulkanTexture tex)
    {
        _uninitializedTextures.Remove(tex);
        _dirtySampledTextures.Remove(tex);
    }

    internal void FlushTexturesForShaderRead(IntPtr cmd, VulkanTexture? excludeTarget, Dictionary<VulkanTexture, uint> initialLayouts)
    {
        int totalPending = _uninitializedTextures.Count + _dirtySampledTextures.Count;
        if (totalPending == 0) return;

        if (_barrierScratch.Length < totalPending)
            _barrierScratch = new VkImageMemoryBarrier[NextPowerOfTwo(totalPending)];

        int count = 0;
        uint srcStage = 0;

        if (_uninitializedTextures.Count > 0)
        {
            bool keepTarget = false;
            foreach (var tex in _uninitializedTextures)
            {
                if (tex.IsDisposed) continue;
                if (ReferenceEquals(tex, excludeTarget)) { keepTarget = true; continue; }
                if (tex.CurrentLayout == VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL) continue;
                initialLayouts.TryAdd(tex, tex.CurrentLayout);
                _barrierScratch[count++] = MakeBarrier(tex.Image, VkConstants.VK_IMAGE_LAYOUT_UNDEFINED, VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, 0, VkConstants.VK_ACCESS_SHADER_READ_BIT);
                srcStage |= VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
                tex.CurrentLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            }
            _uninitializedTextures.Clear();
            if (keepTarget && excludeTarget is not null) _uninitializedTextures.Add(excludeTarget);
        }

        if (_dirtySampledTextures.Count > 0)
        {
            bool keepTarget = false;
            foreach (var tex in _dirtySampledTextures)
            {
                if (tex.IsDisposed) continue;
                if (ReferenceEquals(tex, excludeTarget)) { keepTarget = true; continue; }
                if (tex.CurrentLayout == VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL) continue;
                initialLayouts.TryAdd(tex, tex.CurrentLayout);
                VulkanFormats.GetStageAndAccess(tex.CurrentLayout, out uint st, out uint acc);
                _barrierScratch[count++] = MakeBarrier(tex.Image, tex.CurrentLayout, VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL, acc, VkConstants.VK_ACCESS_SHADER_READ_BIT);
                srcStage |= st;
                tex.CurrentLayout = VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL;
            }
            _dirtySampledTextures.Clear();
            if (keepTarget && excludeTarget is not null) _dirtySampledTextures.Add(excludeTarget);
        }

        if (count == 0) return;
        fixed (VkImageMemoryBarrier* pBarriers = _barrierScratch)
        {
            _api.CmdPipelineBarrier(
                cmd,
                srcStage == 0 ? VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT : srcStage,
                VkConstants.VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT,
                0,
                0, null,
                0, null,
                (uint)count, pBarriers);
        }
    }

    internal static VkImageMemoryBarrier MakeBarrier(ulong image, uint oldLayout, uint newLayout, uint srcAccess, uint dstAccess) => new()
    {
        sType = VkConstants.VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER,
        srcAccessMask = srcAccess,
        dstAccessMask = dstAccess,
        oldLayout = oldLayout,
        newLayout = newLayout,
        srcQueueFamilyIndex = VkConstants.VK_QUEUE_FAMILY_IGNORED,
        dstQueueFamilyIndex = VkConstants.VK_QUEUE_FAMILY_IGNORED,
        image = image,
        subresourceRange = new VkImageSubresourceRange
        {
            aspectMask = VkConstants.VK_IMAGE_ASPECT_COLOR_BIT,
            baseMipLevel = 0,
            levelCount = 1,
            baseArrayLayer = 0,
            layerCount = 1,
        },
    };

    internal void NoteSlotSubmitted(int slotIndex)
    {
        if (_recordingSlot == slotIndex) _recordingSlot = -1;
        _lastSubmittedSlot = slotIndex;
    }

    internal void NoteSlotAborted(int slotIndex)
    {
        if (_recordingSlot == slotIndex) _recordingSlot = -1;
        if (_disposed) return;
        var slot = Slots[slotIndex];
        if (slot.DeferredDeletes.Count == 0) return;
        // 命令列表未提交即丢弃：若前序已提交帧仍在执行，转移到该帧完成后再销毁；否则立即释放。
        if (_lastSubmittedSlot >= 0 && _lastSubmittedSlot != slotIndex && Slots[_lastSubmittedSlot].IsInFlight)
        {
            Slots[_lastSubmittedSlot].DeferredDeletes.AddRange(slot.DeferredDeletes);
            slot.DeferredDeletes.Clear();
        }
        else
        {
            slot.FlushDeferredDeletes();
        }
    }

    internal void ScheduleDestroyTexture(ulong framebuffer, ulong imageView, ulong image, ulong memory)
    {
        if (_disposed) return;
        // 正在录制的命令缓冲（例如 MaskAtlas.EndFrame 在 commands.Submit 之前释放临时大路径页）
        // 必须把销毁延后到该录制槽提交并执行完毕之后，防止 GPU 读到已释放的 VkImage/VkDeviceMemory 触发 DEVICE_LOST。
        if (_recordingSlot >= 0)
        {
            Slots[_recordingSlot].DeferredDeletes.Add(new DeferredResource(framebuffer, imageView, image, 0, memory));
            return;
        }
        if (_lastSubmittedSlot >= 0 && Slots[_lastSubmittedSlot].IsInFlight)
        {
            Slots[_lastSubmittedSlot].DeferredDeletes.Add(new DeferredResource(framebuffer, imageView, image, 0, memory));
            return;
        }
        DestroyResourceNow(framebuffer, imageView, image, 0, memory);
    }

    internal void ScheduleDestroyBuffer(ulong buffer, ulong memory)
    {
        if (_disposed) return;
        if (_recordingSlot >= 0)
        {
            Slots[_recordingSlot].DeferredDeletes.Add(new DeferredResource(0, 0, 0, buffer, memory));
            return;
        }
        if (_lastSubmittedSlot >= 0 && Slots[_lastSubmittedSlot].IsInFlight)
        {
            Slots[_lastSubmittedSlot].DeferredDeletes.Add(new DeferredResource(0, 0, 0, buffer, memory));
            return;
        }
        DestroyResourceNow(0, 0, 0, buffer, memory);
    }

    internal void DestroyResourceNow(ulong framebuffer, ulong imageView, ulong image, ulong buffer, ulong memory)
    {
        if (framebuffer != 0) _api.DestroyFramebuffer(_device, framebuffer, null);
        if (imageView != 0) _api.DestroyImageView(_device, imageView, null);
        if (image != 0) _api.DestroyImage(_device, image, null);
        if (buffer != 0) _api.DestroyBuffer(_device, buffer, null);
        if (memory != 0) _api.FreeMemory(_device, memory, null);
    }

    static int NextPowerOfTwo(int value)
    {
        if (value <= 1) return 1;
        value--;
        value |= value >> 1;
        value |= value >> 2;
        value |= value >> 4;
        value |= value >> 8;
        value |= value >> 16;
        return value + 1;
    }

    void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(VulkanDevice));
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_device != IntPtr.Zero)
            _api.DeviceWaitIdle(_device);

        SavePipelineCache();

        if (Slots is not null)
        {
            for (int i = 0; i < Slots.Length; i++)
                Slots[i]?.Dispose();
        }

        for (int i = 0; i < _readbackPool.Count; i++)
        {
            var r = _readbackPool[i];
            if (r.Memory != 0) _api.UnmapMemory(_device, r.Memory);
            DestroyResourceNow(0, 0, 0, r.Buffer, r.Memory);
        }
        _readbackPool.Clear();

        if (_dummyTexture is not null)
            DestroyResourceNow(0, _dummyTexture.ImageView, _dummyTexture.Image, 0, _dummyTexture.Memory);
        if (_dummyBuffer is not null)
        {
            if (_dummyBuffer.Memory != 0) _api.UnmapMemory(_device, _dummyBuffer.Memory);
            DestroyResourceNow(0, 0, 0, _dummyBuffer.Buffer, _dummyBuffer.Memory);
        }

        foreach (var p in _pipelines.Values)
            if (p != 0) _api.DestroyPipeline(_device, p, null);
        _pipelines.Clear();

        foreach (var rp in _renderPasses.Values)
            if (rp != 0) _api.DestroyRenderPass(_device, rp, null);
        _renderPasses.Clear();

        if (_pipelineCache != 0) _api.DestroyPipelineCache(_device, _pipelineCache, null);
        if (_vertShader != 0) _api.DestroyShaderModule(_device, _vertShader, null);
        if (_fragShader != 0) _api.DestroyShaderModule(_device, _fragShader, null);
        if (_fragFastShader != 0) _api.DestroyShaderModule(_device, _fragFastShader, null);
        if (_fragFilterShader != 0) _api.DestroyShaderModule(_device, _fragFilterShader, null);
        if (_perspectiveVertShader != 0) _api.DestroyShaderModule(_device, _perspectiveVertShader, null);
        if (_perspectiveFragShader != 0) _api.DestroyShaderModule(_device, _perspectiveFragShader, null);
        if (_triangleMeshVertShader != 0) _api.DestroyShaderModule(_device, _triangleMeshVertShader, null);
        if (_triangleMeshFragShader != 0) _api.DestroyShaderModule(_device, _triangleMeshFragShader, null);
        if (_linearSampler != 0) _api.DestroySampler(_device, _linearSampler, null);
        if (_pipelineLayout != 0) _api.DestroyPipelineLayout(_device, _pipelineLayout, null);
        if (_descriptorSetLayout != 0) _api.DestroyDescriptorSetLayout(_device, _descriptorSetLayout, null);

        if (_device != IntPtr.Zero) _api.DestroyDevice(_device, null);
        if (_instance != IntPtr.Zero) _instanceApi.DestroyInstance(_instance, null);
    }

    // ---------------------------------------------------------------- Per-frame resource slot

    readonly struct PooledReadbackBuffer
    {
        public readonly ulong Buffer, Memory;
        public readonly void* Mapped;
        public readonly int Capacity;
        public PooledReadbackBuffer(ulong buffer, ulong memory, void* mapped, int capacity)
        {
            Buffer = buffer; Memory = memory; Mapped = mapped; Capacity = capacity;
        }
    }

    internal readonly struct DescriptorSetKey : IEquatable<DescriptorSetKey>
    {
        public readonly ulong Buf0, Off0, Len0;
        public readonly ulong Buf1, Off1, Len1;
        public readonly ulong View0, View1, View2, View3;

        public DescriptorSetKey(
            ulong buf0, ulong off0, ulong len0,
            ulong buf1, ulong off1, ulong len1,
            ulong view0, ulong view1, ulong view2, ulong view3)
        {
            Buf0 = buf0; Off0 = off0; Len0 = len0;
            Buf1 = buf1; Off1 = off1; Len1 = len1;
            View0 = view0; View1 = view1; View2 = view2; View3 = view3;
        }

        public bool Equals(DescriptorSetKey other) =>
            Buf0 == other.Buf0 && Off0 == other.Off0 && Len0 == other.Len0
            && Buf1 == other.Buf1 && Off1 == other.Off1 && Len1 == other.Len1
            && View0 == other.View0 && View1 == other.View1 && View2 == other.View2 && View3 == other.View3;

        public override bool Equals(object? obj) => obj is DescriptorSetKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = (int)(Buf0 ^ (Buf0 >> 32));
                h = (h * 397) ^ (int)(Off0 ^ (Len0 >> 4));
                h = (h * 397) ^ (int)(Buf1 ^ (Buf1 >> 32));
                h = (h * 397) ^ (int)(Off1 ^ (Len1 >> 4));
                h = (h * 397) ^ (int)(View0 ^ (View0 >> 32));
                h = (h * 397) ^ (int)(View1 ^ (View1 >> 32));
                h = (h * 397) ^ (int)(View2 ^ (View2 >> 32));
                h = (h * 397) ^ (int)(View3 ^ (View3 >> 32));
                return h;
            }
        }
    }

    internal readonly struct DeferredResource
    {
        public readonly ulong Framebuffer, ImageView, Image, Buffer, Memory;
        public DeferredResource(ulong fb, ulong view, ulong img, ulong buf, ulong mem)
        {
            Framebuffer = fb; ImageView = view; Image = img; Buffer = buf; Memory = mem;
        }
    }

    internal sealed class FrameSlot : IDisposable
    {
        readonly VulkanDevice _device;
        readonly ulong _commandPool;
        readonly List<ulong> _descriptorPools = new();
        readonly List<VulkanUploadBuffer> _uploadBuffers = new();
        readonly Dictionary<DescriptorSetKey, ulong> _descriptorCache = new();
        int _activeDescriptorPool;
        int _activeUploadBuffer;
        long _slotEpoch;
        bool _inFlight;
        bool _disposed;

        public readonly IntPtr CommandBuffer;
        public readonly ulong Fence;
        public readonly ulong QueryPool;
        public readonly List<DeferredResource> DeferredDeletes = new();
        // 每个命令缓冲区独占一份布局回滚记录。提交或放弃时清空引用，复用已分配的容量。
        public readonly Dictionary<VulkanTexture, uint> InitialLayouts = new(4);
        public VulkanSubmission? ActiveSubmission;

        public FrameSlot(VulkanDevice device, bool createTimestamps)
        {
            _device = device;
            var api = device.DeviceApi;

            var cpInfo = new VkCommandPoolCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
                flags = VkConstants.VK_COMMAND_POOL_CREATE_TRANSIENT_BIT | VkConstants.VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT,
                queueFamilyIndex = device.QueueFamilyIndex,
            };
            ulong cp = 0;
            VulkanFormats.Check(api.CreateCommandPool(device.Handle, &cpInfo, null, &cp), "vkCreateCommandPool", device);
            _commandPool = cp;

            var cbInfo = new VkCommandBufferAllocateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO,
                commandPool = _commandPool,
                level = VkConstants.VK_COMMAND_BUFFER_LEVEL_PRIMARY,
                commandBufferCount = 1,
            };
            IntPtr cb = IntPtr.Zero;
            VulkanFormats.Check(api.AllocateCommandBuffers(device.Handle, &cbInfo, &cb), "vkAllocateCommandBuffers", device);
            CommandBuffer = cb;

            var fenceInfo = new VkFenceCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_FENCE_CREATE_INFO,
                flags = VkConstants.VK_FENCE_CREATE_SIGNALED_BIT,
            };
            ulong fence = 0;
            VulkanFormats.Check(api.CreateFence(device.Handle, &fenceInfo, null, &fence), "vkCreateFence", device);
            Fence = fence;

            if (createTimestamps)
            {
                var qpInfo = new VkQueryPoolCreateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO,
                    queryType = VkConstants.VK_QUERY_TYPE_TIMESTAMP,
                    queryCount = 2,
                };
                ulong qp = 0;
                if (api.CreateQueryPool(device.Handle, &qpInfo, null, &qp) == VkConstants.VK_SUCCESS)
                    QueryPool = qp;
            }

            _descriptorPools.Add(CreateDescriptorPoolChunk());
        }

        public bool IsInFlight => _inFlight;

        public void MarkSubmitted(VulkanSubmission submission)
        {
            _inFlight = true;
            ActiveSubmission = submission;
        }

        public void MarkCompleted()
        {
            _inFlight = false;
            ActiveSubmission = null;
            FlushDeferredDeletes();
        }

        public void WaitAndReset()
        {
            if (_inFlight)
            {
                ulong f = Fence;
                VulkanFormats.Check(_device.DeviceApi.WaitForFences(_device.Handle, 1, &f, VkConstants.VK_TRUE, ulong.MaxValue), "vkWaitForFences", _device);
                ActiveSubmission?.CaptureGpuTimeAfterFence();
                _inFlight = false;
                ActiveSubmission = null;
            }

            FlushDeferredDeletes();
            VulkanFormats.Check(_device.DeviceApi.ResetCommandPool(_device.Handle, _commandPool, 0), "vkResetCommandPool", _device);

            for (int i = 0; i < _descriptorPools.Count; i++)
                VulkanFormats.Check(_device.DeviceApi.ResetDescriptorPool(_device.Handle, _descriptorPools[i], 0), "vkResetDescriptorPool", _device);
            _activeDescriptorPool = 0;
            _descriptorCache.Clear();

            _slotEpoch++;
            // 按高水位字节上限（16 MB/槽）与空闲 TTL（120 轮次）保留上传块：
            // 持续大上传（如高 DPI 路径/纹理）零逐帧 vkAllocateMemory；峰值回落后自动收缩，防显存长期滞留。
            long retainedBytes = 0;
            for (int i = 0; i < _uploadBuffers.Count; i++)
                retainedBytes += _uploadBuffers[i].Length;
            for (int i = _uploadBuffers.Count - 1; i >= 1; i--)
            {
                var buf = _uploadBuffers[i];
                bool expired = (_slotEpoch - buf.LastUsedEpoch) > UploadChunkIdleTtlEpochs;
                bool overBudget = retainedBytes > MaxRetainedUploadBytesPerSlot;
                if (expired || overBudget)
                {
                    retainedBytes -= buf.Length;
                    _uploadBuffers.RemoveAt(i);
                    if (buf.Memory != 0) _device.DeviceApi.UnmapMemory(_device.Handle, buf.Memory);
                    _device.DestroyResourceNow(0, 0, 0, buf.Buffer, buf.Memory);
                }
            }
            for (int i = 0; i < _uploadBuffers.Count; i++)
                _uploadBuffers[i].Reset();
            _activeUploadBuffer = 0;
        }

        public bool TryGetCachedDescriptorSet(in DescriptorSetKey key, out ulong set) =>
            _descriptorCache.TryGetValue(key, out set);

        public void CacheDescriptorSet(in DescriptorSetKey key, ulong set) =>
            _descriptorCache[key] = set;

        public ulong AllocateDescriptorSet()
        {
            ulong layout = _device.DescriptorSetLayout;
            while (true)
            {
                var allocInfo = new VkDescriptorSetAllocateInfo
                {
                    sType = VkConstants.VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO,
                    descriptorPool = _descriptorPools[_activeDescriptorPool],
                    descriptorSetCount = 1,
                    pSetLayouts = &layout,
                };
                ulong set = 0;
                int res = _device.DeviceApi.AllocateDescriptorSets(_device.Handle, &allocInfo, &set);
                if (res == VkConstants.VK_SUCCESS) return set;

                if (res == VkConstants.VK_ERROR_OUT_OF_POOL_MEMORY || res == VkConstants.VK_ERROR_FRAGMENTED_POOL)
                {
                    _activeDescriptorPool++;
                    if (_activeDescriptorPool >= _descriptorPools.Count)
                        _descriptorPools.Add(CreateDescriptorPoolChunk());
                    continue;
                }
                VulkanFormats.Check(res, "vkAllocateDescriptorSets", _device);
            }
        }

        public GpuBufferRange AllocateUpload(ReadOnlySpan<byte> data, int alignment)
        {
            var range = AllocateUploadRaw(data.Length, alignment, out var buf, out int offset);
            if (data.Length > 0) data.CopyTo(new Span<byte>(buf.MappedPtr + offset, data.Length));
            return range;
        }

        public GpuBufferRange AllocateUploadRaw(int length, int alignment, out VulkanUploadBuffer buffer, out int offset)
        {
            int allocLen = Math.Max(length, 16);
            for (int i = _activeUploadBuffer; i < _uploadBuffers.Count; i++)
            {
                if (_uploadBuffers[i].TryAllocate(allocLen, alignment, out offset))
                {
                    _activeUploadBuffer = i;
                    buffer = _uploadBuffers[i];
                    buffer.LastUsedEpoch = _slotEpoch;
                    return new GpuBufferRange(buffer, offset, length);
                }
            }

            int prevSize = _uploadBuffers.Count > 0 ? _uploadBuffers[_uploadBuffers.Count - 1].Length : DefaultUploadChunkSize / 2;
            int grown = Math.Min(MaxUploadChunkGrowSize, Math.Max(DefaultUploadChunkSize, prevSize * 2));
            int chunkSize = Math.Max(grown, NextPowerOfTwo(allocLen + alignment));
            var buf = _device.CreateUploadBuffer(chunkSize);
            buf.LastUsedEpoch = _slotEpoch;
            _uploadBuffers.Add(buf);
            _activeUploadBuffer = _uploadBuffers.Count - 1;
            if (!buf.TryAllocate(allocLen, alignment, out offset))
                throw new GpuException($"Failed to allocate {length} bytes from Vulkan upload buffer.");
            buffer = buf;
            return new GpuBufferRange(buf, offset, length);
        }

        ulong CreateDescriptorPoolChunk()
        {
            var sizes = stackalloc VkDescriptorPoolSize[2];
            sizes[0] = new VkDescriptorPoolSize
            {
                type = VkConstants.VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,
                descriptorCount = (uint)(DescriptorSetsPerPool * 2),
            };
            sizes[1] = new VkDescriptorPoolSize
            {
                type = VkConstants.VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER,
                descriptorCount = (uint)(DescriptorSetsPerPool * 4),
            };
            var info = new VkDescriptorPoolCreateInfo
            {
                sType = VkConstants.VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO,
                maxSets = DescriptorSetsPerPool,
                poolSizeCount = 2,
                pPoolSizes = sizes,
            };
            ulong pool = 0;
            VulkanFormats.Check(_device.DeviceApi.CreateDescriptorPool(_device.Handle, &info, null, &pool), "vkCreateDescriptorPool", _device);
            return pool;
        }

        public void FlushDeferredDeletes()
        {
            for (int i = 0; i < DeferredDeletes.Count; i++)
            {
                var d = DeferredDeletes[i];
                _device.DestroyResourceNow(d.Framebuffer, d.ImageView, d.Image, d.Buffer, d.Memory);
            }
            DeferredDeletes.Clear();
        }

        public void Trim(bool aggressive)
        {
            if (_disposed) return;
            if (_inFlight)
            {
                if (!aggressive)
                {
                    int status = _device.DeviceApi.GetFenceStatus(_device.Handle, Fence);
                    if (status != VkConstants.VK_SUCCESS) return;
                }
                ActiveSubmission?.CaptureGpuTimeAfterFence();
                MarkCompleted();
            }
            else
            {
                FlushDeferredDeletes();
            }

            if (aggressive)
            {
                for (int i = 0; i < _uploadBuffers.Count; i++)
                {
                    var b = _uploadBuffers[i];
                    if (b.Memory != 0) _device.DeviceApi.UnmapMemory(_device.Handle, b.Memory);
                    _device.DestroyResourceNow(0, 0, 0, b.Buffer, b.Memory);
                }
                _uploadBuffers.Clear();
                _activeUploadBuffer = 0;

                for (int i = _descriptorPools.Count - 1; i >= 1; i--)
                {
                    if (_descriptorPools[i] != 0)
                        _device.DeviceApi.DestroyDescriptorPool(_device.Handle, _descriptorPools[i], null);
                    _descriptorPools.RemoveAt(i);
                }
                if (_descriptorPools.Count > 0 && _descriptorPools[0] != 0)
                    _device.DeviceApi.ResetDescriptorPool(_device.Handle, _descriptorPools[0], 0);
                _activeDescriptorPool = 0;
                _descriptorCache.Clear();
                return;
            }

            long retainedBytes = 0;
            for (int i = 0; i < _uploadBuffers.Count; i++)
                retainedBytes += _uploadBuffers[i].Length;
            for (int i = _uploadBuffers.Count - 1; i >= 1; i--)
            {
                var buf = _uploadBuffers[i];
                bool expired = (_slotEpoch - buf.LastUsedEpoch) > UploadChunkIdleTtlEpochs;
                bool overBudget = retainedBytes > MaxRetainedUploadBytesPerSlot;
                if (expired || overBudget)
                {
                    retainedBytes -= buf.Length;
                    _uploadBuffers.RemoveAt(i);
                    if (buf.Memory != 0) _device.DeviceApi.UnmapMemory(_device.Handle, buf.Memory);
                    _device.DestroyResourceNow(0, 0, 0, buf.Buffer, buf.Memory);
                }
            }
            if (_activeUploadBuffer >= _uploadBuffers.Count)
                _activeUploadBuffer = 0;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            FlushDeferredDeletes();

            for (int i = 0; i < _uploadBuffers.Count; i++)
            {
                var b = _uploadBuffers[i];
                if (b.Memory != 0) _device.DeviceApi.UnmapMemory(_device.Handle, b.Memory);
                _device.DestroyResourceNow(0, 0, 0, b.Buffer, b.Memory);
            }
            _uploadBuffers.Clear();

            for (int i = 0; i < _descriptorPools.Count; i++)
                if (_descriptorPools[i] != 0) _device.DeviceApi.DestroyDescriptorPool(_device.Handle, _descriptorPools[i], null);
            _descriptorPools.Clear();

            if (QueryPool != 0) _device.DeviceApi.DestroyQueryPool(_device.Handle, QueryPool, null);
            if (Fence != 0) _device.DeviceApi.DestroyFence(_device.Handle, Fence, null);
            if (_commandPool != 0) _device.DeviceApi.DestroyCommandPool(_device.Handle, _commandPool, null);
        }
    }
}
