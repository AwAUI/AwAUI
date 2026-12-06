using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.Rhi.Vulkan.Interop;

/// <summary>
/// Vulkan 全局入口点表（从 libvulkan / libMoltenVK 动态装载 <c>vkGetInstanceProcAddr</c> 后解析）。
/// 全部调用使用 blittable 非托管函数指针（<c>delegate* unmanaged[Stdcall]</c>，Win32 x86 为 stdcall、
/// x64/arm64 与 Unix 为原生 C ABI），零 GC 分配、零 AOT 动态代码依赖。
/// </summary>
internal sealed unsafe class VulkanLoader
{
    public readonly IntPtr LibraryHandle;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr> GetInstanceProcAddr;
    public readonly delegate* unmanaged[Stdcall]<byte*, uint*, VkExtensionProperties*, int> EnumerateInstanceExtensionProperties;
    public readonly delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, IntPtr*, int> CreateInstance;

    VulkanLoader(
        IntPtr libraryHandle,
        delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr> getInstanceProcAddr,
        delegate* unmanaged[Stdcall]<byte*, uint*, VkExtensionProperties*, int> enumerateInstanceExtensionProperties,
        delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, IntPtr*, int> createInstance)
    {
        LibraryHandle = libraryHandle;
        GetInstanceProcAddr = getInstanceProcAddr;
        EnumerateInstanceExtensionProperties = enumerateInstanceExtensionProperties;
        CreateInstance = createInstance;
    }

    public static VulkanLoader? TryLoad()
    {
        var lib = VulkanLibraryLoader.TryLoadVulkan();
        if (lib == IntPtr.Zero) return null;

        var gipaPtr = VulkanLibraryLoader.TryGetExport(lib, "vkGetInstanceProcAddr");
        if (gipaPtr == IntPtr.Zero) return null;

        var gipa = (delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr>)gipaPtr;
        var enumExt = GetProc(gipa, IntPtr.Zero, "vkEnumerateInstanceExtensionProperties");
        var createInst = GetProc(gipa, IntPtr.Zero, "vkCreateInstance");
        if (enumExt == IntPtr.Zero || createInst == IntPtr.Zero) return null;

        return new VulkanLoader(
            lib,
            gipa,
            (delegate* unmanaged[Stdcall]<byte*, uint*, VkExtensionProperties*, int>)enumExt,
            (delegate* unmanaged[Stdcall]<VkInstanceCreateInfo*, void*, IntPtr*, int>)createInst);
    }

    public HashSet<string> EnumerateInstanceExtensions()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        uint count = 0;
        if (EnumerateInstanceExtensionProperties(null, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return set;

        var props = new VkExtensionProperties[count];
        fixed (VkExtensionProperties* pProps = props)
        {
            if (EnumerateInstanceExtensionProperties(null, &count, pProps) != VkConstants.VK_SUCCESS)
                return set;
            for (int i = 0; i < count; i++)
                set.Add(ReadAsciiZ(pProps[i].extensionName, (int)VkConstants.VK_MAX_EXTENSION_NAME_SIZE));
        }
        return set;
    }

    internal static IntPtr GetProc(delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr> gipa, IntPtr instance, string name)
    {
        byte* buf = stackalloc byte[128];
        int len = Math.Min(name.Length, 127);
        for (int i = 0; i < len; i++) buf[i] = (byte)name[i];
        buf[len] = 0;
        return gipa(instance, buf);
    }

    internal static string ReadAsciiZ(byte* ptr, int maxLen)
    {
        int len = 0;
        while (len < maxLen && ptr[len] != 0) len++;
        return len == 0 ? string.Empty : Encoding.UTF8.GetString(ptr, len);
    }
}

/// <summary>VkInstance 级函数指针表（含物理设备枚举、队列查询与六大平台表面扩展）。</summary>
internal sealed unsafe class VulkanInstanceApi
{
    public readonly IntPtr Instance;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, void*, void> DestroyInstance;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int> EnumeratePhysicalDevices;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceProperties*, void> GetPhysicalDeviceProperties;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceMemoryProperties*, void> GetPhysicalDeviceMemoryProperties;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint*, VkQueueFamilyProperties*, void> GetPhysicalDeviceQueueFamilyProperties;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, byte*, uint*, VkExtensionProperties*, int> EnumerateDeviceExtensionProperties;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkDeviceCreateInfo*, void*, IntPtr*, int> CreateDevice;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr> GetDeviceProcAddr;

    // Optional WSI surface functions
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroySurfaceKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint*, int> GetPhysicalDeviceSurfaceSupportKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, VkSurfaceCapabilitiesKHR*, int> GetPhysicalDeviceSurfaceCapabilitiesKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, VkSurfaceFormatKHR*, int> GetPhysicalDeviceSurfaceFormatsKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, uint*, int> GetPhysicalDeviceSurfacePresentModesKHR;

    // Optional platform surface creation entry points
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkSurfaceCreateInfoOHOS*, void*, ulong*, int> CreateSurfaceOHOS;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkAndroidSurfaceCreateInfoKHR*, void*, ulong*, int> CreateAndroidSurfaceKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkWin32SurfaceCreateInfoKHR*, void*, ulong*, int> CreateWin32SurfaceKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkXlibSurfaceCreateInfoKHR*, void*, ulong*, int> CreateXlibSurfaceKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkWaylandSurfaceCreateInfoKHR*, void*, ulong*, int> CreateWaylandSurfaceKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkMetalSurfaceCreateInfoEXT*, void*, ulong*, int> CreateMetalSurfaceEXT;

    // Optional physical device properties2 (for deviceUUID / deviceLUID)
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceProperties2*, void> GetPhysicalDeviceProperties2KHR;

    public VulkanInstanceApi(VulkanLoader loader, IntPtr instance)
    {
        Instance = instance;
        IntPtr LoadReq(string name)
        {
            var p = VulkanLoader.GetProc(loader.GetInstanceProcAddr, instance, name);
            if (p == IntPtr.Zero) throw new InvalidOperationException($"Missing required Vulkan instance function '{name}'.");
            return p;
        }
        IntPtr LoadOpt(string name) => VulkanLoader.GetProc(loader.GetInstanceProcAddr, instance, name);

        DestroyInstance = (delegate* unmanaged[Stdcall]<IntPtr, void*, void>)LoadReq("vkDestroyInstance");
        EnumeratePhysicalDevices = (delegate* unmanaged[Stdcall]<IntPtr, uint*, IntPtr*, int>)LoadReq("vkEnumeratePhysicalDevices");
        GetPhysicalDeviceProperties = (delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceProperties*, void>)LoadReq("vkGetPhysicalDeviceProperties");
        GetPhysicalDeviceMemoryProperties = (delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceMemoryProperties*, void>)LoadReq("vkGetPhysicalDeviceMemoryProperties");
        GetPhysicalDeviceQueueFamilyProperties = (delegate* unmanaged[Stdcall]<IntPtr, uint*, VkQueueFamilyProperties*, void>)LoadReq("vkGetPhysicalDeviceQueueFamilyProperties");
        EnumerateDeviceExtensionProperties = (delegate* unmanaged[Stdcall]<IntPtr, byte*, uint*, VkExtensionProperties*, int>)LoadReq("vkEnumerateDeviceExtensionProperties");
        CreateDevice = (delegate* unmanaged[Stdcall]<IntPtr, VkDeviceCreateInfo*, void*, IntPtr*, int>)LoadReq("vkCreateDevice");
        GetDeviceProcAddr = (delegate* unmanaged[Stdcall]<IntPtr, byte*, IntPtr>)LoadReq("vkGetDeviceProcAddr");

        DestroySurfaceKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)LoadOpt("vkDestroySurfaceKHR");
        GetPhysicalDeviceSurfaceSupportKHR = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint*, int>)LoadOpt("vkGetPhysicalDeviceSurfaceSupportKHR");
        GetPhysicalDeviceSurfaceCapabilitiesKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, VkSurfaceCapabilitiesKHR*, int>)LoadOpt("vkGetPhysicalDeviceSurfaceCapabilitiesKHR");
        GetPhysicalDeviceSurfaceFormatsKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, VkSurfaceFormatKHR*, int>)LoadOpt("vkGetPhysicalDeviceSurfaceFormatsKHR");
        GetPhysicalDeviceSurfacePresentModesKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, uint*, int>)LoadOpt("vkGetPhysicalDeviceSurfacePresentModesKHR");

        CreateSurfaceOHOS = (delegate* unmanaged[Stdcall]<IntPtr, VkSurfaceCreateInfoOHOS*, void*, ulong*, int>)LoadOpt("vkCreateSurfaceOHOS");
        CreateAndroidSurfaceKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkAndroidSurfaceCreateInfoKHR*, void*, ulong*, int>)LoadOpt("vkCreateAndroidSurfaceKHR");
        CreateWin32SurfaceKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkWin32SurfaceCreateInfoKHR*, void*, ulong*, int>)LoadOpt("vkCreateWin32SurfaceKHR");
        CreateXlibSurfaceKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkXlibSurfaceCreateInfoKHR*, void*, ulong*, int>)LoadOpt("vkCreateXlibSurfaceKHR");
        CreateWaylandSurfaceKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkWaylandSurfaceCreateInfoKHR*, void*, ulong*, int>)LoadOpt("vkCreateWaylandSurfaceKHR");
        CreateMetalSurfaceEXT = (delegate* unmanaged[Stdcall]<IntPtr, VkMetalSurfaceCreateInfoEXT*, void*, ulong*, int>)LoadOpt("vkCreateMetalSurfaceEXT");

        var props2Ptr = LoadOpt("vkGetPhysicalDeviceProperties2KHR");
        if (props2Ptr == IntPtr.Zero) props2Ptr = LoadOpt("vkGetPhysicalDeviceProperties2");
        GetPhysicalDeviceProperties2KHR = (delegate* unmanaged[Stdcall]<IntPtr, VkPhysicalDeviceProperties2*, void>)props2Ptr;
    }

    public HashSet<string> EnumerateDeviceExtensions(IntPtr physicalDevice)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        uint count = 0;
        if (EnumerateDeviceExtensionProperties(physicalDevice, null, &count, null) != VkConstants.VK_SUCCESS || count == 0)
            return set;
        var props = new VkExtensionProperties[count];
        fixed (VkExtensionProperties* pProps = props)
        {
            if (EnumerateDeviceExtensionProperties(physicalDevice, null, &count, pProps) != VkConstants.VK_SUCCESS)
                return set;
            for (int i = 0; i < count; i++)
                set.Add(VulkanLoader.ReadAsciiZ(pProps[i].extensionName, (int)VkConstants.VK_MAX_EXTENSION_NAME_SIZE));
        }
        return set;
    }
}

/// <summary>VkDevice 级函数指针表（通过 <c>vkGetDeviceProcAddr</c> 直接分发，绕过 Loader 跳转层）。</summary>
internal sealed unsafe class VulkanDeviceApi
{
    public readonly IntPtr Device;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, void*, void> DestroyDevice;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void> GetDeviceQueue;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, int> DeviceWaitIdle;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, int> QueueWaitIdle;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, VkSubmitInfo*, ulong, int> QueueSubmit;

    // Memory & Buffers & Images
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkMemoryAllocateInfo*, void*, ulong*, int> AllocateMemory;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> FreeMemory;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, uint, void**, int> MapMemory;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void> UnmapMemory;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkBufferCreateInfo*, void*, ulong*, int> CreateBuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyBuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, VkMemoryRequirements*, void> GetBufferMemoryRequirements;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, int> BindBufferMemory;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkImageCreateInfo*, void*, ulong*, int> CreateImage;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyImage;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, VkMemoryRequirements*, void> GetImageMemoryRequirements;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, int> BindImageMemory;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkImageViewCreateInfo*, void*, ulong*, int> CreateImageView;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyImageView;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkSamplerCreateInfo*, void*, ulong*, int> CreateSampler;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroySampler;

    // Shaders, Descriptors, RenderPass, Framebuffer, Pipelines
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkShaderModuleCreateInfo*, void*, ulong*, int> CreateShaderModule;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyShaderModule;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPipelineCacheCreateInfo*, void*, ulong*, int> CreatePipelineCache;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyPipelineCache;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorSetLayoutCreateInfo*, void*, ulong*, int> CreateDescriptorSetLayout;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyDescriptorSetLayout;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPipelineLayoutCreateInfo*, void*, ulong*, int> CreatePipelineLayout;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyPipelineLayout;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkRenderPassCreateInfo*, void*, ulong*, int> CreateRenderPass;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyRenderPass;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkFramebufferCreateInfo*, void*, ulong*, int> CreateFramebuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyFramebuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, VkGraphicsPipelineCreateInfo*, void*, ulong*, int> CreateGraphicsPipelines;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyPipeline;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorPoolCreateInfo*, void*, ulong*, int> CreateDescriptorPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyDescriptorPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int> ResetDescriptorPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorSetAllocateInfo*, ulong*, int> AllocateDescriptorSets;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, VkWriteDescriptorSet*, uint, void*, void> UpdateDescriptorSets;

    // Command Pools & Buffers & Commands
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkCommandPoolCreateInfo*, void*, ulong*, int> CreateCommandPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyCommandPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int> ResetCommandPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkCommandBufferAllocateInfo*, IntPtr*, int> AllocateCommandBuffers;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkCommandBufferBeginInfo*, int> BeginCommandBuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, int> EndCommandBuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, int> ResetCommandBuffer;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void*, uint, void*, uint, VkImageMemoryBarrier*, void> CmdPipelineBarrier;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, uint, uint, VkBufferImageCopy*, void> CmdCopyBufferToImage;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, ulong, uint, VkBufferImageCopy*, void> CmdCopyImageToBuffer;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, ulong, uint, uint, VkImageCopy*, void> CmdCopyImage;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkRenderPassBeginInfo*, uint, void> CmdBeginRenderPass;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, void> CmdEndRenderPass;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, void> CmdBindPipeline;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, uint, VkViewport*, void> CmdSetViewport;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, uint, VkRect2D*, void> CmdSetScissor;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint, uint, ulong*, uint, uint*, void> CmdBindDescriptorSets;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, uint, void*, void> CmdPushConstants;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void> CmdDraw;

    // Sync & Queries
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkFenceCreateInfo*, void*, ulong*, int> CreateFence;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyFence;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong*, uint, ulong, int> WaitForFences;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong*, int> ResetFences;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, int> GetFenceStatus;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkSemaphoreCreateInfo*, void*, ulong*, int> CreateSemaphore;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroySemaphore;

    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkQueryPoolCreateInfo*, void*, ulong*, int> CreateQueryPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroyQueryPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, void> CmdResetQueryPool;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint, void> CmdWriteTimestamp;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, UIntPtr, void*, ulong, uint, int> GetQueryPoolResults;

    // Optional Swapchain KHR
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkSwapchainCreateInfoKHR*, void*, ulong*, int> CreateSwapchainKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void> DestroySwapchainKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, ulong*, int> GetSwapchainImagesKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, ulong, uint*, int> AcquireNextImageKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, VkPresentInfoKHR*, int> QueuePresentKHR;

    // Optional External Memory entry points
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, int, VkMemoryFdPropertiesKHR*, int> GetMemoryFdPropertiesKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, VkMemoryWin32HandlePropertiesKHR*, int> GetMemoryWin32HandlePropertiesKHR;
    public readonly delegate* unmanaged[Stdcall]<IntPtr, IntPtr, VkAndroidHardwareBufferPropertiesANDROID*, int> GetAndroidHardwareBufferPropertiesANDROID;

    public VulkanDeviceApi(VulkanInstanceApi instanceApi, IntPtr device)
    {
        Device = device;
        IntPtr Load(string name, bool required)
        {
            byte* buf = stackalloc byte[128];
            int len = Math.Min(name.Length, 127);
            for (int i = 0; i < len; i++) buf[i] = (byte)name[i];
            buf[len] = 0;
            IntPtr p = instanceApi.GetDeviceProcAddr(device, buf);
            if (p == IntPtr.Zero && required)
                throw new InvalidOperationException($"Missing required Vulkan device function '{name}'.");
            return p;
        }
        IntPtr Req(string name) => Load(name, required: true);
        IntPtr Opt(string name) => Load(name, required: false);

        DestroyDevice = (delegate* unmanaged[Stdcall]<IntPtr, void*, void>)Req("vkDestroyDevice");
        GetDeviceQueue = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, void>)Req("vkGetDeviceQueue");
        DeviceWaitIdle = (delegate* unmanaged[Stdcall]<IntPtr, int>)Req("vkDeviceWaitIdle");
        QueueWaitIdle = (delegate* unmanaged[Stdcall]<IntPtr, int>)Req("vkQueueWaitIdle");
        QueueSubmit = (delegate* unmanaged[Stdcall]<IntPtr, uint, VkSubmitInfo*, ulong, int>)Req("vkQueueSubmit");

        AllocateMemory = (delegate* unmanaged[Stdcall]<IntPtr, VkMemoryAllocateInfo*, void*, ulong*, int>)Req("vkAllocateMemory");
        FreeMemory = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkFreeMemory");
        MapMemory = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, uint, void**, int>)Req("vkMapMemory");
        UnmapMemory = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void>)Req("vkUnmapMemory");

        CreateBuffer = (delegate* unmanaged[Stdcall]<IntPtr, VkBufferCreateInfo*, void*, ulong*, int>)Req("vkCreateBuffer");
        DestroyBuffer = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyBuffer");
        GetBufferMemoryRequirements = (delegate* unmanaged[Stdcall]<IntPtr, ulong, VkMemoryRequirements*, void>)Req("vkGetBufferMemoryRequirements");
        BindBufferMemory = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, int>)Req("vkBindBufferMemory");

        CreateImage = (delegate* unmanaged[Stdcall]<IntPtr, VkImageCreateInfo*, void*, ulong*, int>)Req("vkCreateImage");
        DestroyImage = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyImage");
        GetImageMemoryRequirements = (delegate* unmanaged[Stdcall]<IntPtr, ulong, VkMemoryRequirements*, void>)Req("vkGetImageMemoryRequirements");
        BindImageMemory = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, int>)Req("vkBindImageMemory");

        CreateImageView = (delegate* unmanaged[Stdcall]<IntPtr, VkImageViewCreateInfo*, void*, ulong*, int>)Req("vkCreateImageView");
        DestroyImageView = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyImageView");
        CreateSampler = (delegate* unmanaged[Stdcall]<IntPtr, VkSamplerCreateInfo*, void*, ulong*, int>)Req("vkCreateSampler");
        DestroySampler = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroySampler");

        CreateShaderModule = (delegate* unmanaged[Stdcall]<IntPtr, VkShaderModuleCreateInfo*, void*, ulong*, int>)Req("vkCreateShaderModule");
        DestroyShaderModule = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyShaderModule");
        CreatePipelineCache = (delegate* unmanaged[Stdcall]<IntPtr, VkPipelineCacheCreateInfo*, void*, ulong*, int>)Req("vkCreatePipelineCache");
        DestroyPipelineCache = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyPipelineCache");
        CreateDescriptorSetLayout = (delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorSetLayoutCreateInfo*, void*, ulong*, int>)Req("vkCreateDescriptorSetLayout");
        DestroyDescriptorSetLayout = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyDescriptorSetLayout");
        CreatePipelineLayout = (delegate* unmanaged[Stdcall]<IntPtr, VkPipelineLayoutCreateInfo*, void*, ulong*, int>)Req("vkCreatePipelineLayout");
        DestroyPipelineLayout = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyPipelineLayout");
        CreateRenderPass = (delegate* unmanaged[Stdcall]<IntPtr, VkRenderPassCreateInfo*, void*, ulong*, int>)Req("vkCreateRenderPass");
        DestroyRenderPass = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyRenderPass");
        CreateFramebuffer = (delegate* unmanaged[Stdcall]<IntPtr, VkFramebufferCreateInfo*, void*, ulong*, int>)Req("vkCreateFramebuffer");
        DestroyFramebuffer = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyFramebuffer");
        CreateGraphicsPipelines = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, VkGraphicsPipelineCreateInfo*, void*, ulong*, int>)Req("vkCreateGraphicsPipelines");
        DestroyPipeline = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyPipeline");

        CreateDescriptorPool = (delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorPoolCreateInfo*, void*, ulong*, int>)Req("vkCreateDescriptorPool");
        DestroyDescriptorPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyDescriptorPool");
        ResetDescriptorPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)Req("vkResetDescriptorPool");
        AllocateDescriptorSets = (delegate* unmanaged[Stdcall]<IntPtr, VkDescriptorSetAllocateInfo*, ulong*, int>)Req("vkAllocateDescriptorSets");
        UpdateDescriptorSets = (delegate* unmanaged[Stdcall]<IntPtr, uint, VkWriteDescriptorSet*, uint, void*, void>)Req("vkUpdateDescriptorSets");

        CreateCommandPool = (delegate* unmanaged[Stdcall]<IntPtr, VkCommandPoolCreateInfo*, void*, ulong*, int>)Req("vkCreateCommandPool");
        DestroyCommandPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyCommandPool");
        ResetCommandPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, int>)Req("vkResetCommandPool");
        AllocateCommandBuffers = (delegate* unmanaged[Stdcall]<IntPtr, VkCommandBufferAllocateInfo*, IntPtr*, int>)Req("vkAllocateCommandBuffers");
        BeginCommandBuffer = (delegate* unmanaged[Stdcall]<IntPtr, VkCommandBufferBeginInfo*, int>)Req("vkBeginCommandBuffer");
        EndCommandBuffer = (delegate* unmanaged[Stdcall]<IntPtr, int>)Req("vkEndCommandBuffer");
        ResetCommandBuffer = (delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Req("vkResetCommandBuffer");

        CmdPipelineBarrier = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void*, uint, void*, uint, VkImageMemoryBarrier*, void>)Req("vkCmdPipelineBarrier");
        CmdCopyBufferToImage = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, uint, uint, VkBufferImageCopy*, void>)Req("vkCmdCopyBufferToImage");
        CmdCopyImageToBuffer = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, ulong, uint, VkBufferImageCopy*, void>)Req("vkCmdCopyImageToBuffer");
        CmdCopyImage = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, ulong, uint, uint, VkImageCopy*, void>)Req("vkCmdCopyImage");
        CmdBeginRenderPass = (delegate* unmanaged[Stdcall]<IntPtr, VkRenderPassBeginInfo*, uint, void>)Req("vkCmdBeginRenderPass");
        CmdEndRenderPass = (delegate* unmanaged[Stdcall]<IntPtr, void>)Req("vkCmdEndRenderPass");
        CmdBindPipeline = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, void>)Req("vkCmdBindPipeline");
        CmdSetViewport = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, VkViewport*, void>)Req("vkCmdSetViewport");
        CmdSetScissor = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, VkRect2D*, void>)Req("vkCmdSetScissor");
        CmdBindDescriptorSets = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint, uint, ulong*, uint, uint*, void>)Req("vkCmdBindDescriptorSets");
        CmdPushConstants = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, uint, void*, void>)Req("vkCmdPushConstants");
        CmdDraw = (delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint, uint, void>)Req("vkCmdDraw");

        CreateFence = (delegate* unmanaged[Stdcall]<IntPtr, VkFenceCreateInfo*, void*, ulong*, int>)Req("vkCreateFence");
        DestroyFence = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyFence");
        WaitForFences = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong*, uint, ulong, int>)Req("vkWaitForFences");
        ResetFences = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong*, int>)Req("vkResetFences");
        GetFenceStatus = (delegate* unmanaged[Stdcall]<IntPtr, ulong, int>)Req("vkGetFenceStatus");
        CreateSemaphore = (delegate* unmanaged[Stdcall]<IntPtr, VkSemaphoreCreateInfo*, void*, ulong*, int>)Req("vkCreateSemaphore");
        DestroySemaphore = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroySemaphore");

        CreateQueryPool = (delegate* unmanaged[Stdcall]<IntPtr, VkQueryPoolCreateInfo*, void*, ulong*, int>)Req("vkCreateQueryPool");
        DestroyQueryPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Req("vkDestroyQueryPool");
        CmdResetQueryPool = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, void>)Req("vkCmdResetQueryPool");
        CmdWriteTimestamp = (delegate* unmanaged[Stdcall]<IntPtr, uint, ulong, uint, void>)Req("vkCmdWriteTimestamp");
        GetQueryPoolResults = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint, uint, UIntPtr, void*, ulong, uint, int>)Req("vkGetQueryPoolResults");

        CreateSwapchainKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkSwapchainCreateInfoKHR*, void*, ulong*, int>)Opt("vkCreateSwapchainKHR");
        DestroySwapchainKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, void*, void>)Opt("vkDestroySwapchainKHR");
        GetSwapchainImagesKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, uint*, ulong*, int>)Opt("vkGetSwapchainImagesKHR");
        AcquireNextImageKHR = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, ulong, ulong, uint*, int>)Opt("vkAcquireNextImageKHR");
        QueuePresentKHR = (delegate* unmanaged[Stdcall]<IntPtr, VkPresentInfoKHR*, int>)Opt("vkQueuePresentKHR");

        GetMemoryFdPropertiesKHR = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, VkMemoryFdPropertiesKHR*, int>)Opt("vkGetMemoryFdPropertiesKHR");
        GetMemoryWin32HandlePropertiesKHR = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, VkMemoryWin32HandlePropertiesKHR*, int>)Opt("vkGetMemoryWin32HandlePropertiesKHR");
        GetAndroidHardwareBufferPropertiesANDROID = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, VkAndroidHardwareBufferPropertiesANDROID*, int>)Opt("vkGetAndroidHardwareBufferPropertiesANDROID");
    }
}
