using System;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Vulkan.Interop;

// 全部 Vulkan 1.0 + WSI + 跨平台表面扩展的 blittable 结构体定义。
// Dispatchable 句柄（VkInstance/VkPhysicalDevice/VkDevice/VkQueue/VkCommandBuffer）为 IntPtr；
// Non-dispatchable 句柄（VkBuffer/VkImage/VkDeviceMemory/...）全架构恒为 ulong（uint64_t）。

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkApplicationInfo
{
    public uint sType;
    public void* pNext;
    public byte* pApplicationName;
    public uint applicationVersion;
    public byte* pEngineName;
    public uint engineVersion;
    public uint apiVersion;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkInstanceCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public VkApplicationInfo* pApplicationInfo;
    public uint enabledLayerCount;
    public byte** ppEnabledLayerNames;
    public uint enabledExtensionCount;
    public byte** ppEnabledExtensionNames;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkExtensionProperties
{
    public fixed byte extensionName[(int)VkConstants.VK_MAX_EXTENSION_NAME_SIZE];
    public uint specVersion;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkExtent2D
{
    public uint width;
    public uint height;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkExtent3D
{
    public uint width;
    public uint height;
    public uint depth;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkOffset2D
{
    public int x;
    public int y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkOffset3D
{
    public int x;
    public int y;
    public int z;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkRect2D
{
    public VkOffset2D offset;
    public VkExtent2D extent;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkViewport
{
    public float x;
    public float y;
    public float width;
    public float height;
    public float minDepth;
    public float maxDepth;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPhysicalDeviceLimits
{
    public uint maxImageDimension1D;
    public uint maxImageDimension2D;
    public uint maxImageDimension3D;
    public uint maxImageDimensionCube;
    public uint maxImageArrayLayers;
    public uint maxTexelBufferElements;
    public uint maxUniformBufferRange;
    public uint maxStorageBufferRange;
    public uint maxPushConstantsSize;
    public uint maxMemoryAllocationCount;
    public uint maxSamplerAllocationCount;
    public ulong bufferImageGranularity;
    public ulong sparseAddressSpaceSize;
    public uint maxBoundDescriptorSets;
    public uint maxPerStageDescriptorSamplers;
    public uint maxPerStageDescriptorUniformBuffers;
    public uint maxPerStageDescriptorStorageBuffers;
    public uint maxPerStageDescriptorSampledImages;
    public uint maxPerStageDescriptorStorageImages;
    public uint maxPerStageDescriptorInputAttachments;
    public uint maxPerStageResources;
    public uint maxDescriptorSetSamplers;
    public uint maxDescriptorSetUniformBuffers;
    public uint maxDescriptorSetUniformBuffersDynamic;
    public uint maxDescriptorSetStorageBuffers;
    public uint maxDescriptorSetStorageBuffersDynamic;
    public uint maxDescriptorSetSampledImages;
    public uint maxDescriptorSetStorageImages;
    public uint maxDescriptorSetInputAttachments;
    public uint maxVertexInputAttributes;
    public uint maxVertexInputBindings;
    public uint maxVertexInputAttributeOffset;
    public uint maxVertexInputBindingStride;
    public uint maxVertexOutputComponents;
    public uint maxTessellationGenerationLevel;
    public uint maxTessellationPatchSize;
    public uint maxTessellationControlPerVertexInputComponents;
    public uint maxTessellationControlPerVertexOutputComponents;
    public uint maxTessellationControlPerPatchOutputComponents;
    public uint maxTessellationControlTotalOutputComponents;
    public uint maxTessellationEvaluationInputComponents;
    public uint maxTessellationEvaluationOutputComponents;
    public uint maxGeometryShaderInvocations;
    public uint maxGeometryInputComponents;
    public uint maxGeometryOutputComponents;
    public uint maxGeometryOutputVertices;
    public uint maxGeometryTotalOutputComponents;
    public uint maxFragmentInputComponents;
    public uint maxFragmentOutputAttachments;
    public uint maxFragmentDualSrcAttachments;
    public uint maxFragmentCombinedOutputResources;
    public uint maxComputeSharedMemorySize;
    public fixed uint maxComputeWorkGroupCount[3];
    public uint maxComputeWorkGroupInvocations;
    public fixed uint maxComputeWorkGroupSize[3];
    public uint subPixelPrecisionBits;
    public uint subTexelPrecisionBits;
    public uint mipmapPrecisionBits;
    public uint maxDrawIndexedIndexValue;
    public uint maxDrawIndirectCount;
    public float maxSamplerLodBias;
    public float maxSamplerAnisotropy;
    public uint maxViewports;
    public fixed uint maxViewportDimensions[2];
    public fixed float viewportBoundsRange[2];
    public uint viewportSubPixelBits;
    public UIntPtr minMemoryMapAlignment;
    public ulong minTexelBufferOffsetAlignment;
    public ulong minUniformBufferOffsetAlignment;
    public ulong minStorageBufferOffsetAlignment;
    public int minTexelOffset;
    public uint maxTexelOffset;
    public int minTexelGatherOffset;
    public uint maxTexelGatherOffset;
    public float minInterpolationOffset;
    public float maxInterpolationOffset;
    public uint subPixelInterpolationOffsetBits;
    public uint maxFramebufferWidth;
    public uint maxFramebufferHeight;
    public uint maxFramebufferLayers;
    public uint framebufferColorSampleCounts;
    public uint framebufferDepthSampleCounts;
    public uint framebufferStencilSampleCounts;
    public uint framebufferNoAttachmentsSampleCounts;
    public uint maxColorAttachments;
    public uint sampledImageColorSampleCounts;
    public uint sampledImageIntegerSampleCounts;
    public uint sampledImageDepthSampleCounts;
    public uint sampledImageStencilSampleCounts;
    public uint storageImageSampleCounts;
    public uint maxSampleMaskWords;
    public uint timestampComputeAndGraphics;
    public float timestampPeriod;
    public uint maxClipDistances;
    public uint maxCullDistances;
    public uint maxCombinedClipAndCullDistances;
    public uint discreteQueuePriorities;
    public fixed float pointSizeRange[2];
    public fixed float lineWidthRange[2];
    public float pointSizeGranularity;
    public float lineWidthGranularity;
    public uint strictLines;
    public uint standardSampleLocations;
    public ulong optimalBufferCopyOffsetAlignment;
    public ulong optimalBufferCopyRowPitchAlignment;
    public ulong nonCoherentAtomSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkPhysicalDeviceSparseProperties
{
    public uint residencyStandard2DBlockShape;
    public uint residencyStandard2DMultisampleBlockShape;
    public uint residencyStandard3DBlockShape;
    public uint residencyAlignedMipSize;
    public uint residencyNonResidentStrict;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPhysicalDeviceProperties
{
    public uint apiVersion;
    public uint driverVersion;
    public uint vendorID;
    public uint deviceID;
    public uint deviceType;
    public fixed byte deviceName[(int)VkConstants.VK_MAX_PHYSICAL_DEVICE_NAME_SIZE];
    public fixed byte pipelineCacheUUID[(int)VkConstants.VK_UUID_SIZE];
    public VkPhysicalDeviceLimits limits;
    public VkPhysicalDeviceSparseProperties sparseProperties;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkMemoryType
{
    public uint propertyFlags;
    public uint heapIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkMemoryHeap
{
    public ulong size;
    public uint flags;
    public uint _pad;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPhysicalDeviceMemoryProperties
{
    public uint memoryTypeCount;
    public fixed uint memoryTypesRaw[(int)VkConstants.VK_MAX_MEMORY_TYPES * 2];
    public uint memoryHeapCount;
    public fixed ulong memoryHeapsRaw[(int)VkConstants.VK_MAX_MEMORY_HEAPS * 2];

    public uint GetMemoryTypePropertyFlags(int index) => memoryTypesRaw[index * 2];
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkQueueFamilyProperties
{
    public uint queueFlags;
    public uint queueCount;
    public uint timestampValidBits;
    public VkExtent3D minImageTransferGranularity;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDeviceQueueCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint queueFamilyIndex;
    public uint queueCount;
    public float* pQueuePriorities;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDeviceCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint queueCreateInfoCount;
    public VkDeviceQueueCreateInfo* pQueueCreateInfos;
    public uint enabledLayerCount;
    public byte** ppEnabledLayerNames;
    public uint enabledExtensionCount;
    public byte** ppEnabledExtensionNames;
    public void* pEnabledFeatures;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkMemoryRequirements
{
    public ulong size;
    public ulong alignment;
    public uint memoryTypeBits;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkMemoryAllocateInfo
{
    public uint sType;
    public void* pNext;
    public ulong allocationSize;
    public uint memoryTypeIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkBufferCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public ulong size;
    public uint usage;
    public uint sharingMode;
    public uint queueFamilyIndexCount;
    public uint* pQueueFamilyIndices;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImageCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint imageType;
    public uint format;
    public VkExtent3D extent;
    public uint mipLevels;
    public uint arrayLayers;
    public uint samples;
    public uint tiling;
    public uint usage;
    public uint sharingMode;
    public uint queueFamilyIndexCount;
    public uint* pQueueFamilyIndices;
    public uint initialLayout;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkComponentMapping
{
    public uint r;
    public uint g;
    public uint b;
    public uint a;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkImageSubresourceRange
{
    public uint aspectMask;
    public uint baseMipLevel;
    public uint levelCount;
    public uint baseArrayLayer;
    public uint layerCount;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImageViewCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public ulong image;
    public uint viewType;
    public uint format;
    public VkComponentMapping components;
    public VkImageSubresourceRange subresourceRange;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSamplerCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint magFilter;
    public uint minFilter;
    public uint mipmapMode;
    public uint addressModeU;
    public uint addressModeV;
    public uint addressModeW;
    public float mipLodBias;
    public uint anisotropyEnable;
    public float maxAnisotropy;
    public uint compareEnable;
    public uint compareOp;
    public float minLod;
    public float maxLod;
    public uint borderColor;
    public uint unnormalizedCoordinates;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkShaderModuleCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public UIntPtr codeSize;
    public uint* pCode;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineCacheCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public UIntPtr initialDataSize;
    public void* pInitialData;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDescriptorSetLayoutBinding
{
    public uint binding;
    public uint descriptorType;
    public uint descriptorCount;
    public uint stageFlags;
    public ulong* pImmutableSamplers;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDescriptorSetLayoutCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint bindingCount;
    public VkDescriptorSetLayoutBinding* pBindings;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkPushConstantRange
{
    public uint stageFlags;
    public uint offset;
    public uint size;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineLayoutCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint setLayoutCount;
    public ulong* pSetLayouts;
    public uint pushConstantRangeCount;
    public VkPushConstantRange* pPushConstantRanges;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkAttachmentDescription
{
    public uint flags;
    public uint format;
    public uint samples;
    public uint loadOp;
    public uint storeOp;
    public uint stencilLoadOp;
    public uint stencilStoreOp;
    public uint initialLayout;
    public uint finalLayout;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkAttachmentReference
{
    public uint attachment;
    public uint layout;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSubpassDescription
{
    public uint flags;
    public uint pipelineBindPoint;
    public uint inputAttachmentCount;
    public VkAttachmentReference* pInputAttachments;
    public uint colorAttachmentCount;
    public VkAttachmentReference* pColorAttachments;
    public VkAttachmentReference* pResolveAttachments;
    public VkAttachmentReference* pDepthStencilAttachment;
    public uint preserveAttachmentCount;
    public uint* pPreserveAttachments;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkSubpassDependency
{
    public uint srcSubpass;
    public uint dstSubpass;
    public uint srcStageMask;
    public uint dstStageMask;
    public uint srcAccessMask;
    public uint dstAccessMask;
    public uint dependencyFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkRenderPassCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint attachmentCount;
    public VkAttachmentDescription* pAttachments;
    public uint subpassCount;
    public VkSubpassDescription* pSubpasses;
    public uint dependencyCount;
    public VkSubpassDependency* pDependencies;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkFramebufferCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public ulong renderPass;
    public uint attachmentCount;
    public ulong* pAttachments;
    public uint width;
    public uint height;
    public uint layers;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineShaderStageCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint stage;
    public ulong module;
    public byte* pName;
    public void* pSpecializationInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineVertexInputStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint vertexBindingDescriptionCount;
    public void* pVertexBindingDescriptions;
    public uint vertexAttributeDescriptionCount;
    public void* pVertexAttributeDescriptions;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineInputAssemblyStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint topology;
    public uint primitiveRestartEnable;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineViewportStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint viewportCount;
    public VkViewport* pViewports;
    public uint scissorCount;
    public VkRect2D* pScissors;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineRasterizationStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint depthClampEnable;
    public uint rasterizerDiscardEnable;
    public uint polygonMode;
    public uint cullMode;
    public uint frontFace;
    public uint depthBiasEnable;
    public float depthBiasConstantFactor;
    public float depthBiasClamp;
    public float depthBiasSlopeFactor;
    public float lineWidth;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineMultisampleStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint rasterizationSamples;
    public uint sampleShadingEnable;
    public float minSampleShading;
    public uint* pSampleMask;
    public uint alphaToCoverageEnable;
    public uint alphaToOneEnable;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkPipelineColorBlendAttachmentState
{
    public uint blendEnable;
    public uint srcColorBlendFactor;
    public uint dstColorBlendFactor;
    public uint colorBlendOp;
    public uint srcAlphaBlendFactor;
    public uint dstAlphaBlendFactor;
    public uint alphaBlendOp;
    public uint colorWriteMask;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineColorBlendStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint logicOpEnable;
    public uint logicOp;
    public uint attachmentCount;
    public VkPipelineColorBlendAttachmentState* pAttachments;
    public fixed float blendConstants[4];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPipelineDynamicStateCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint dynamicStateCount;
    public uint* pDynamicStates;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkGraphicsPipelineCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint stageCount;
    public VkPipelineShaderStageCreateInfo* pStages;
    public VkPipelineVertexInputStateCreateInfo* pVertexInputState;
    public VkPipelineInputAssemblyStateCreateInfo* pInputAssemblyState;
    public void* pTessellationState;
    public VkPipelineViewportStateCreateInfo* pViewportState;
    public VkPipelineRasterizationStateCreateInfo* pRasterizationState;
    public VkPipelineMultisampleStateCreateInfo* pMultisampleState;
    public void* pDepthStencilState;
    public VkPipelineColorBlendStateCreateInfo* pColorBlendState;
    public VkPipelineDynamicStateCreateInfo* pDynamicState;
    public ulong layout;
    public ulong renderPass;
    public uint subpass;
    public ulong basePipelineHandle;
    public int basePipelineIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkCommandPoolCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint queueFamilyIndex;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkCommandBufferAllocateInfo
{
    public uint sType;
    public void* pNext;
    public ulong commandPool;
    public uint level;
    public uint commandBufferCount;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkCommandBufferBeginInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public void* pInheritanceInfo;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkDescriptorPoolSize
{
    public uint type;
    public uint descriptorCount;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDescriptorPoolCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint maxSets;
    public uint poolSizeCount;
    public VkDescriptorPoolSize* pPoolSizes;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkDescriptorSetAllocateInfo
{
    public uint sType;
    public void* pNext;
    public ulong descriptorPool;
    public uint descriptorSetCount;
    public ulong* pSetLayouts;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkDescriptorBufferInfo
{
    public ulong buffer;
    public ulong offset;
    public ulong range;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkDescriptorImageInfo
{
    public ulong sampler;
    public ulong imageView;
    public uint imageLayout;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkWriteDescriptorSet
{
    public uint sType;
    public void* pNext;
    public ulong dstSet;
    public uint dstBinding;
    public uint dstArrayElement;
    public uint descriptorCount;
    public uint descriptorType;
    public VkDescriptorImageInfo* pImageInfo;
    public VkDescriptorBufferInfo* pBufferInfo;
    public ulong* pTexelBufferView;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImageMemoryBarrier
{
    public uint sType;
    public void* pNext;
    public uint srcAccessMask;
    public uint dstAccessMask;
    public uint oldLayout;
    public uint newLayout;
    public uint srcQueueFamilyIndex;
    public uint dstQueueFamilyIndex;
    public ulong image;
    public VkImageSubresourceRange subresourceRange;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkImageSubresourceLayers
{
    public uint aspectMask;
    public uint mipLevel;
    public uint baseArrayLayer;
    public uint layerCount;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkBufferImageCopy
{
    public ulong bufferOffset;
    public uint bufferRowLength;
    public uint bufferImageHeight;
    public VkImageSubresourceLayers imageSubresource;
    public VkOffset3D imageOffset;
    public VkExtent3D imageExtent;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkImageCopy
{
    public VkImageSubresourceLayers srcSubresource;
    public VkOffset3D srcOffset;
    public VkImageSubresourceLayers dstSubresource;
    public VkOffset3D dstOffset;
    public VkExtent3D extent;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkClearColorValue
{
    public fixed float float32[4];
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkRenderPassBeginInfo
{
    public uint sType;
    public void* pNext;
    public ulong renderPass;
    public ulong framebuffer;
    public VkRect2D renderArea;
    public uint clearValueCount;
    public VkClearColorValue* pClearValues;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSubmitInfo
{
    public uint sType;
    public void* pNext;
    public uint waitSemaphoreCount;
    public ulong* pWaitSemaphores;
    public uint* pWaitDstStageMask;
    public uint commandBufferCount;
    public IntPtr* pCommandBuffers;
    public uint signalSemaphoreCount;
    public ulong* pSignalSemaphores;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkFenceCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSemaphoreCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkQueryPoolCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public uint queryType;
    public uint queryCount;
    public uint pipelineStatistics;
}

// ---------------------------------------------------------------- WSI & Platform Surface CreateInfos

[StructLayout(LayoutKind.Sequential)]
internal struct VkSurfaceCapabilitiesKHR
{
    public uint minImageCount;
    public uint maxImageCount;
    public VkExtent2D currentExtent;
    public VkExtent2D minImageExtent;
    public VkExtent2D maxImageExtent;
    public uint maxImageArrayLayers;
    public uint supportedTransforms;
    public uint currentTransform;
    public uint supportedCompositeAlpha;
    public uint supportedUsageFlags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct VkSurfaceFormatKHR
{
    public uint format;
    public uint colorSpace;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSwapchainCreateInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public ulong surface;
    public uint minImageCount;
    public uint imageFormat;
    public uint imageColorSpace;
    public VkExtent2D imageExtent;
    public uint imageArrayLayers;
    public uint imageUsage;
    public uint imageSharingMode;
    public uint queueFamilyIndexCount;
    public uint* pQueueFamilyIndices;
    public uint preTransform;
    public uint compositeAlpha;
    public uint presentMode;
    public uint clipped;
    public ulong oldSwapchain;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPresentInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint waitSemaphoreCount;
    public ulong* pWaitSemaphores;
    public uint swapchainCount;
    public ulong* pSwapchains;
    public uint* pImageIndices;
    public int* pResults;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkSurfaceCreateInfoOHOS
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr window;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkAndroidSurfaceCreateInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr window;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkWin32SurfaceCreateInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr hinstance;
    public IntPtr hwnd;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkXlibSurfaceCreateInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr dpy;
    public IntPtr window;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkWaylandSurfaceCreateInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr display;
    public IntPtr surface;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkMetalSurfaceCreateInfoEXT
{
    public uint sType;
    public void* pNext;
    public uint flags;
    public IntPtr pLayer;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPhysicalDeviceProperties2
{
    public uint sType;
    public void* pNext;
    public VkPhysicalDeviceProperties properties;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkPhysicalDeviceIDProperties
{
    public uint sType;
    public void* pNext;
    public fixed byte deviceUUID[(int)VkConstants.VK_UUID_SIZE];
    public fixed byte driverUUID[(int)VkConstants.VK_UUID_SIZE];
    public fixed byte deviceLUID[(int)VkConstants.VK_LUID_SIZE];
    public uint deviceNodeMask;
    public uint deviceLUIDValid;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkExternalMemoryImageCreateInfo
{
    public uint sType;
    public void* pNext;
    public uint handleTypes;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkMemoryDedicatedAllocateInfo
{
    public uint sType;
    public void* pNext;
    public ulong image;
    public ulong buffer;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImportMemoryFdInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint handleType;
    public int fd;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkMemoryFdPropertiesKHR
{
    public uint sType;
    public void* pNext;
    public uint memoryTypeBits;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImportMemoryWin32HandleInfoKHR
{
    public uint sType;
    public void* pNext;
    public uint handleType;
    public IntPtr handle;
    public void* name;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkMemoryWin32HandlePropertiesKHR
{
    public uint sType;
    public void* pNext;
    public uint memoryTypeBits;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkImportAndroidHardwareBufferInfoANDROID
{
    public uint sType;
    public void* pNext;
    public IntPtr buffer;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct VkAndroidHardwareBufferPropertiesANDROID
{
    public uint sType;
    public void* pNext;
    public ulong allocationSize;
    public uint memoryTypeBits;
}
