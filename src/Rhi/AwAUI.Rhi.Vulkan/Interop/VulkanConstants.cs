namespace AwAUI.Rhi.Vulkan.Interop;

/// <summary>Vulkan 1.0 + WSI + 跨平台表面扩展常量（严格对齐 vulkan_core.h 与 vulkan_ohos.h）。</summary>
internal static class VkConstants
{
    public static uint MakeApiVersion(uint variant, uint major, uint minor, uint patch) =>
        (variant << 29) | (major << 22) | (minor << 12) | patch;

    public static readonly uint VK_API_VERSION_1_0 = MakeApiVersion(0, 1, 0, 0);
    public const uint VK_TRUE = 1;
    public const uint VK_FALSE = 0;
    public const uint VK_SUBPASS_EXTERNAL = ~0u;
    public const uint VK_QUEUE_FAMILY_IGNORED = ~0u;
    public const ulong VK_WHOLE_SIZE = ~0UL;
    public const uint VK_MAX_PHYSICAL_DEVICE_NAME_SIZE = 256;
    public const uint VK_UUID_SIZE = 16;
    public const uint VK_LUID_SIZE = 8;
    public const uint VK_MAX_EXTENSION_NAME_SIZE = 256;
    public const uint VK_MAX_MEMORY_TYPES = 32;
    public const uint VK_MAX_MEMORY_HEAPS = 16;

    // VkResult
    public const int VK_SUCCESS = 0;
    public const int VK_NOT_READY = 1;
    public const int VK_TIMEOUT = 2;
    public const int VK_SUBOPTIMAL_KHR = 1000001003;
    public const int VK_ERROR_OUT_OF_HOST_MEMORY = -1;
    public const int VK_ERROR_OUT_OF_DEVICE_MEMORY = -2;
    public const int VK_ERROR_INITIALIZATION_FAILED = -3;
    public const int VK_ERROR_DEVICE_LOST = -4;
    public const int VK_ERROR_SURFACE_LOST_KHR = -1000000000;
    public const int VK_ERROR_OUT_OF_DATE_KHR = -1000001004;
    public const int VK_ERROR_FRAGMENTED_POOL = -12;
    public const int VK_ERROR_OUT_OF_POOL_MEMORY = -1000069000;
    public const int VK_ERROR_INVALID_EXTERNAL_HANDLE = -1000072003;

    // VkStructureType
    public const uint VK_STRUCTURE_TYPE_APPLICATION_INFO = 0;
    public const uint VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO = 1;
    public const uint VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO = 2;
    public const uint VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO = 3;
    public const uint VK_STRUCTURE_TYPE_SUBMIT_INFO = 4;
    public const uint VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO = 5;
    public const uint VK_STRUCTURE_TYPE_FENCE_CREATE_INFO = 8;
    public const uint VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO = 9;
    public const uint VK_STRUCTURE_TYPE_QUERY_POOL_CREATE_INFO = 11;
    public const uint VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO = 12;
    public const uint VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO = 14;
    public const uint VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO = 15;
    public const uint VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO = 16;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO = 17;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO = 18;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_VERTEX_INPUT_STATE_CREATE_INFO = 19;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_INPUT_ASSEMBLY_STATE_CREATE_INFO = 20;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_VIEWPORT_STATE_CREATE_INFO = 22;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_RASTERIZATION_STATE_CREATE_INFO = 23;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_MULTISAMPLE_STATE_CREATE_INFO = 24;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_COLOR_BLEND_STATE_CREATE_INFO = 26;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_DYNAMIC_STATE_CREATE_INFO = 27;
    public const uint VK_STRUCTURE_TYPE_GRAPHICS_PIPELINE_CREATE_INFO = 28;
    public const uint VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO = 30;
    public const uint VK_STRUCTURE_TYPE_SAMPLER_CREATE_INFO = 31;
    public const uint VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO = 32;
    public const uint VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO = 33;
    public const uint VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO = 34;
    public const uint VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET = 35;
    public const uint VK_STRUCTURE_TYPE_FRAMEBUFFER_CREATE_INFO = 37;
    public const uint VK_STRUCTURE_TYPE_RENDER_PASS_CREATE_INFO = 38;
    public const uint VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO = 39;
    public const uint VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO = 40;
    public const uint VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO = 42;
    public const uint VK_STRUCTURE_TYPE_RENDER_PASS_BEGIN_INFO = 43;
    public const uint VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER = 45;
    public const uint VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR = 1000001000;
    public const uint VK_STRUCTURE_TYPE_PRESENT_INFO_KHR = 1000001001;
    public const uint VK_STRUCTURE_TYPE_XLIB_SURFACE_CREATE_INFO_KHR = 1000004000;
    public const uint VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR = 1000006000;
    public const uint VK_STRUCTURE_TYPE_ANDROID_SURFACE_CREATE_INFO_KHR = 1000008000;
    public const uint VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR = 1000009000;
    public const uint VK_STRUCTURE_TYPE_METAL_SURFACE_CREATE_INFO_EXT = 1000217000;
    public const uint VK_STRUCTURE_TYPE_SURFACE_CREATE_INFO_OHOS = 1000685000;

    // External memory / properties2 structure types
    public const uint VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2 = 1000059001;
    public const uint VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES = 1000071004;
    public const uint VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO = 1000072001;
    public const uint VK_STRUCTURE_TYPE_IMPORT_MEMORY_WIN32_HANDLE_INFO_KHR = 1000073000;
    public const uint VK_STRUCTURE_TYPE_MEMORY_WIN32_HANDLE_PROPERTIES_KHR = 1000073002;
    public const uint VK_STRUCTURE_TYPE_IMPORT_MEMORY_FD_INFO_KHR = 1000074000;
    public const uint VK_STRUCTURE_TYPE_MEMORY_FD_PROPERTIES_KHR = 1000074001;
    public const uint VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO = 1000127001;
    public const uint VK_STRUCTURE_TYPE_ANDROID_HARDWARE_BUFFER_PROPERTIES_ANDROID = 1000129001;
    public const uint VK_STRUCTURE_TYPE_IMPORT_ANDROID_HARDWARE_BUFFER_INFO_ANDROID = 1000129003;

    // Instance / Device flags
    public const uint VK_INSTANCE_CREATE_ENUMERATE_PORTABILITY_BIT_KHR = 0x00000001;

    // Extension names
    public const string VK_KHR_SURFACE_EXTENSION_NAME = "VK_KHR_surface";
    public const string VK_KHR_SWAPCHAIN_EXTENSION_NAME = "VK_KHR_swapchain";
    public const string VK_KHR_PORTABILITY_ENUMERATION_EXTENSION_NAME = "VK_KHR_portability_enumeration";
    public const string VK_KHR_PORTABILITY_SUBSET_EXTENSION_NAME = "VK_KHR_portability_subset";
    public const string VK_OHOS_SURFACE_EXTENSION_NAME = "VK_OHOS_surface";
    public const string VK_KHR_ANDROID_SURFACE_EXTENSION_NAME = "VK_KHR_android_surface";
    public const string VK_KHR_WIN32_SURFACE_EXTENSION_NAME = "VK_KHR_win32_surface";
    public const string VK_KHR_XLIB_SURFACE_EXTENSION_NAME = "VK_KHR_xlib_surface";
    public const string VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME = "VK_KHR_wayland_surface";
    public const string VK_EXT_METAL_SURFACE_EXTENSION_NAME = "VK_EXT_metal_surface";
    public const string VK_KHR_GET_PHYSICAL_DEVICE_PROPERTIES_2_EXTENSION_NAME = "VK_KHR_get_physical_device_properties2";
    public const string VK_KHR_EXTERNAL_MEMORY_CAPABILITIES_EXTENSION_NAME = "VK_KHR_external_memory_capabilities";
    public const string VK_KHR_EXTERNAL_SEMAPHORE_CAPABILITIES_EXTENSION_NAME = "VK_KHR_external_semaphore_capabilities";
    public const string VK_KHR_EXTERNAL_MEMORY_EXTENSION_NAME = "VK_KHR_external_memory";
    public const string VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME = "VK_KHR_external_memory_fd";
    public const string VK_EXT_EXTERNAL_MEMORY_DMA_BUF_EXTENSION_NAME = "VK_EXT_external_memory_dma_buf";
    public const string VK_KHR_EXTERNAL_MEMORY_WIN32_EXTENSION_NAME = "VK_KHR_external_memory_win32";
    public const string VK_KHR_EXTERNAL_SEMAPHORE_EXTENSION_NAME = "VK_KHR_external_semaphore";
    public const string VK_KHR_EXTERNAL_SEMAPHORE_FD_EXTENSION_NAME = "VK_KHR_external_semaphore_fd";
    public const string VK_KHR_EXTERNAL_SEMAPHORE_WIN32_EXTENSION_NAME = "VK_KHR_external_semaphore_win32";
    public const string VK_KHR_GET_MEMORY_REQUIREMENTS_2_EXTENSION_NAME = "VK_KHR_get_memory_requirements2";
    public const string VK_KHR_DEDICATED_ALLOCATION_EXTENSION_NAME = "VK_KHR_dedicated_allocation";
    public const string VK_KHR_MAINTENANCE1_EXTENSION_NAME = "VK_KHR_maintenance1";
    public const string VK_KHR_BIND_MEMORY_2_EXTENSION_NAME = "VK_KHR_bind_memory2";
    public const string VK_KHR_SAMPLER_YCBCR_CONVERSION_EXTENSION_NAME = "VK_KHR_sampler_ycbcr_conversion";
    public const string VK_EXT_QUEUE_FAMILY_FOREIGN_EXTENSION_NAME = "VK_EXT_queue_family_foreign";
    public const string VK_ANDROID_EXTERNAL_MEMORY_ANDROID_HARDWARE_BUFFER_EXTENSION_NAME = "VK_ANDROID_external_memory_android_hardware_buffer";

    // VkExternalMemoryHandleTypeFlagBits
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_FD_BIT = 0x00000001;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_WIN32_BIT = 0x00000002;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_OPAQUE_WIN32_KMT_BIT = 0x00000004;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_BIT = 0x00000008;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D11_TEXTURE_KMT_BIT = 0x00000010;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_DMA_BUF_BIT_EXT = 0x00000200;
    public const uint VK_EXTERNAL_MEMORY_HANDLE_TYPE_ANDROID_HARDWARE_BUFFER_BIT_ANDROID = 0x00000400;

    // VkPhysicalDeviceType
    public const uint VK_PHYSICAL_DEVICE_TYPE_OTHER = 0;
    public const uint VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU = 1;
    public const uint VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU = 2;
    public const uint VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU = 3;
    public const uint VK_PHYSICAL_DEVICE_TYPE_CPU = 4;

    // VkQueueFlagBits
    public const uint VK_QUEUE_GRAPHICS_BIT = 0x00000001;

    // VkMemoryPropertyFlagBits
    public const uint VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT = 0x00000001;
    public const uint VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT = 0x00000002;
    public const uint VK_MEMORY_PROPERTY_HOST_COHERENT_BIT = 0x00000004;
    public const uint VK_MEMORY_PROPERTY_HOST_CACHED_BIT = 0x00000008;

    // VkFormat
    public const uint VK_FORMAT_UNDEFINED = 0;
    public const uint VK_FORMAT_R8_UNORM = 9;
    public const uint VK_FORMAT_R8G8B8A8_UNORM = 37;
    public const uint VK_FORMAT_B8G8R8A8_UNORM = 44;
    public const uint VK_FORMAT_R16G16B16A16_SFLOAT = 97;

    // VkColorSpaceKHR
    public const uint VK_COLOR_SPACE_SRGB_NONLINEAR_KHR = 0;

    // VkImageType / ViewType / Tiling / Usage / Aspect / Layout
    public const uint VK_IMAGE_TYPE_2D = 1;
    public const uint VK_IMAGE_VIEW_TYPE_2D = 1;
    public const uint VK_IMAGE_TILING_OPTIMAL = 0;
    public const uint VK_SAMPLE_COUNT_1_BIT = 0x00000001;
    public const uint VK_SHARING_MODE_EXCLUSIVE = 0;

    public const uint VK_IMAGE_USAGE_TRANSFER_SRC_BIT = 0x00000001;
    public const uint VK_IMAGE_USAGE_TRANSFER_DST_BIT = 0x00000002;
    public const uint VK_IMAGE_USAGE_SAMPLED_BIT = 0x00000004;
    public const uint VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT = 0x00000010;

    public const uint VK_IMAGE_ASPECT_COLOR_BIT = 0x00000001;

    public const uint VK_IMAGE_LAYOUT_UNDEFINED = 0;
    public const uint VK_IMAGE_LAYOUT_GENERAL = 1;
    public const uint VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL = 2;
    public const uint VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL = 5;
    public const uint VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL = 6;
    public const uint VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL = 7;
    public const uint VK_IMAGE_LAYOUT_PRESENT_SRC_KHR = 1000001002;

    // VkBufferUsageFlagBits
    public const uint VK_BUFFER_USAGE_TRANSFER_SRC_BIT = 0x00000001;
    public const uint VK_BUFFER_USAGE_TRANSFER_DST_BIT = 0x00000002;
    public const uint VK_BUFFER_USAGE_STORAGE_BUFFER_BIT = 0x00000020;

    // VkSampler / Filter / AddressMode
    public const uint VK_FILTER_NEAREST = 0;
    public const uint VK_FILTER_LINEAR = 1;
    public const uint VK_SAMPLER_MIPMAP_MODE_NEAREST = 0;
    public const uint VK_SAMPLER_ADDRESS_MODE_CLAMP_TO_EDGE = 2;
    public const uint VK_BORDER_COLOR_FLOAT_TRANSPARENT_BLACK = 0;

    // VkComponentSwizzle
    public const uint VK_COMPONENT_SWIZZLE_IDENTITY = 0;

    // VkAttachmentLoadOp / StoreOp
    public const uint VK_ATTACHMENT_LOAD_OP_LOAD = 0;
    public const uint VK_ATTACHMENT_LOAD_OP_CLEAR = 1;
    public const uint VK_ATTACHMENT_LOAD_OP_DONT_CARE = 2;
    public const uint VK_ATTACHMENT_STORE_OP_STORE = 0;
    public const uint VK_ATTACHMENT_STORE_OP_DONT_CARE = 1;

    // VkPipelineBindPoint
    public const uint VK_PIPELINE_BIND_POINT_GRAPHICS = 0;

    // VkShaderStageFlagBits
    public const uint VK_SHADER_STAGE_VERTEX_BIT = 0x00000001;
    public const uint VK_SHADER_STAGE_FRAGMENT_BIT = 0x00000010;

    // VkDescriptorType
    public const uint VK_DESCRIPTOR_TYPE_COMBINED_IMAGE_SAMPLER = 1;
    public const uint VK_DESCRIPTOR_TYPE_STORAGE_BUFFER = 7;

    // VkPrimitiveTopology / PolygonMode / CullMode / FrontFace
    public const uint VK_PRIMITIVE_TOPOLOGY_TRIANGLE_STRIP = 4;
    public const uint VK_POLYGON_MODE_FILL = 0;
    public const uint VK_CULL_MODE_NONE = 0;
    public const uint VK_FRONT_FACE_CLOCKWISE = 1;

    // VkBlendFactor / VkBlendOp / VkColorComponentFlagBits
    public const uint VK_BLEND_FACTOR_ZERO = 0;
    public const uint VK_BLEND_FACTOR_ONE = 1;
    public const uint VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA = 7;
    public const uint VK_BLEND_OP_ADD = 0;
    public const uint VK_BLEND_OP_MAX = 4;
    public const uint VK_COLOR_COMPONENT_RGBA = 0x0000000F;

    // VkDynamicState
    public const uint VK_DYNAMIC_STATE_VIEWPORT = 0;
    public const uint VK_DYNAMIC_STATE_SCISSOR = 1;

    // VkPipelineStageFlagBits
    public const uint VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT = 0x00000001;
    public const uint VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT = 0x00000080;
    public const uint VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT = 0x00000400;
    public const uint VK_PIPELINE_STAGE_TRANSFER_BIT = 0x00001000;
    public const uint VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT = 0x00002000;

    // VkAccessFlagBits
    public const uint VK_ACCESS_SHADER_READ_BIT = 0x00000020;
    public const uint VK_ACCESS_COLOR_ATTACHMENT_READ_BIT = 0x00000080;
    public const uint VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT = 0x00000100;
    public const uint VK_ACCESS_TRANSFER_READ_BIT = 0x00000800;
    public const uint VK_ACCESS_TRANSFER_WRITE_BIT = 0x00001000;

    // VkCommandPoolCreateFlagBits / CommandBufferLevel / Usage
    public const uint VK_COMMAND_POOL_CREATE_TRANSIENT_BIT = 0x00000001;
    public const uint VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT = 0x00000002;
    public const uint VK_COMMAND_BUFFER_LEVEL_PRIMARY = 0;
    public const uint VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT = 0x00000001;

    // VkSubpassContents
    public const uint VK_SUBPASS_CONTENTS_INLINE = 0;

    // VkFenceCreateFlagBits
    public const uint VK_FENCE_CREATE_SIGNALED_BIT = 0x00000001;

    // VkQueryType / VkQueryResultFlagBits
    public const uint VK_QUERY_TYPE_TIMESTAMP = 2;
    public const uint VK_QUERY_RESULT_64_BIT = 0x00000001;

    // VkCompositeAlphaFlagBitsKHR
    public const uint VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR = 0x00000001;
    public const uint VK_COMPOSITE_ALPHA_PRE_MULTIPLIED_BIT_KHR = 0x00000002;
    public const uint VK_COMPOSITE_ALPHA_POST_MULTIPLIED_BIT_KHR = 0x00000004;
    public const uint VK_COMPOSITE_ALPHA_INHERIT_BIT_KHR = 0x00000008;

    // VkPresentModeKHR
    public const uint VK_PRESENT_MODE_IMMEDIATE_KHR = 0;
    public const uint VK_PRESENT_MODE_MAILBOX_KHR = 1;
    public const uint VK_PRESENT_MODE_FIFO_KHR = 2;

    // VkSurfaceTransformFlagBitsKHR
    public const uint VK_SURFACE_TRANSFORM_IDENTITY_BIT_KHR = 0x00000001;
}
