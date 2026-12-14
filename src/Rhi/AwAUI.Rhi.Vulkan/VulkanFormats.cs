using System;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>AwAUI RHI 枚举到 Vulkan 格式、混合状态、清屏色与管线屏障阶段的映射辅助。</summary>
internal static class VulkanFormats
{
    public static uint ToVkFormat(GpuTextureFormat format) => format switch
    {
        GpuTextureFormat.Rgba8Unorm => VkConstants.VK_FORMAT_R8G8B8A8_UNORM,
        GpuTextureFormat.Bgra8Unorm => VkConstants.VK_FORMAT_B8G8R8A8_UNORM,
        GpuTextureFormat.R8Unorm => VkConstants.VK_FORMAT_R8_UNORM,
        GpuTextureFormat.Rgba16Float => VkConstants.VK_FORMAT_R16G16B16A16_SFLOAT,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported Vulkan texture format."),
    };

    public static GpuTextureFormat ToGpuTextureFormat(ExternalGpuPixelFormat format) => format switch
    {
        ExternalGpuPixelFormat.Rgba8Unorm => GpuTextureFormat.Rgba8Unorm,
        ExternalGpuPixelFormat.Bgra8Unorm => GpuTextureFormat.Bgra8Unorm,
        ExternalGpuPixelFormat.Rgba16Float => GpuTextureFormat.Rgba16Float,
        _ => throw new GpuInteropException($"Unsupported external pixel format '{format}'."),
    };

    public static bool TryFromVkFormat(uint vkFormat, out GpuTextureFormat format)
    {
        switch (vkFormat)
        {
            case VkConstants.VK_FORMAT_R8G8B8A8_UNORM:
                format = GpuTextureFormat.Rgba8Unorm;
                return true;
            case VkConstants.VK_FORMAT_B8G8R8A8_UNORM:
                format = GpuTextureFormat.Bgra8Unorm;
                return true;
            case VkConstants.VK_FORMAT_R8_UNORM:
                format = GpuTextureFormat.R8Unorm;
                return true;
            case VkConstants.VK_FORMAT_R16G16B16A16_SFLOAT:
                format = GpuTextureFormat.Rgba16Float;
                return true;
            default:
                format = default;
                return false;
        }
    }

    public static uint ToVkLoadOp(GpuLoadAction load) => load switch
    {
        GpuLoadAction.Load => VkConstants.VK_ATTACHMENT_LOAD_OP_LOAD,
        GpuLoadAction.Clear => VkConstants.VK_ATTACHMENT_LOAD_OP_CLEAR,
        GpuLoadAction.DontCare => VkConstants.VK_ATTACHMENT_LOAD_OP_DONT_CARE,
        _ => throw new ArgumentOutOfRangeException(nameof(load), load, "Unsupported load action."),
    };

    public static VkPipelineColorBlendAttachmentState ToBlendAttachment(GpuBlendState blend) => blend switch
    {
        GpuBlendState.Replace => new VkPipelineColorBlendAttachmentState
        {
            blendEnable = VkConstants.VK_FALSE,
            srcColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ZERO,
            colorBlendOp = VkConstants.VK_BLEND_OP_ADD,
            srcAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ZERO,
            alphaBlendOp = VkConstants.VK_BLEND_OP_ADD,
            colorWriteMask = VkConstants.VK_COLOR_COMPONENT_RGBA,
        },
        GpuBlendState.PremultipliedOver => new VkPipelineColorBlendAttachmentState
        {
            blendEnable = VkConstants.VK_TRUE,
            srcColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA,
            colorBlendOp = VkConstants.VK_BLEND_OP_ADD,
            srcAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE_MINUS_SRC_ALPHA,
            alphaBlendOp = VkConstants.VK_BLEND_OP_ADD,
            colorWriteMask = VkConstants.VK_COLOR_COMPONENT_RGBA,
        },
        GpuBlendState.Max => new VkPipelineColorBlendAttachmentState
        {
            blendEnable = VkConstants.VK_TRUE,
            srcColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstColorBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            colorBlendOp = VkConstants.VK_BLEND_OP_MAX,
            srcAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            dstAlphaBlendFactor = VkConstants.VK_BLEND_FACTOR_ONE,
            alphaBlendOp = VkConstants.VK_BLEND_OP_MAX,
            colorWriteMask = VkConstants.VK_COLOR_COMPONENT_RGBA,
        },
        _ => throw new ArgumentOutOfRangeException(nameof(blend), blend, "Unsupported blend state."),
    };

    /// <summary>非预乘颜色转预乘清屏色（供 Vulkan ClearColorAttachment 使用）。</summary>
    public static unsafe VkClearColorValue ToPremultipliedClearColor(Color color)
    {
        float a = Clamp01(color.A);
        VkClearColorValue value = default;
        value.float32[0] = Clamp01(color.R) * a;
        value.float32[1] = Clamp01(color.G) * a;
        value.float32[2] = Clamp01(color.B) * a;
        value.float32[3] = a;
        return value;
    }

    static float Clamp01(float v) => v < 0f ? 0f : (v > 1f ? 1f : v);

    /// <summary>根据图像布局返回源/目标管线阶段与访问掩码。</summary>
    public static void GetStageAndAccess(uint layout, out uint stageMask, out uint accessMask)
    {
        switch (layout)
        {
            case VkConstants.VK_IMAGE_LAYOUT_UNDEFINED:
                stageMask = VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
                accessMask = 0;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_GENERAL:
                stageMask = VkConstants.VK_PIPELINE_STAGE_TRANSFER_BIT | VkConstants.VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT | VkConstants.VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
                accessMask = VkConstants.VK_ACCESS_TRANSFER_READ_BIT | VkConstants.VK_ACCESS_TRANSFER_WRITE_BIT | VkConstants.VK_ACCESS_SHADER_READ_BIT | VkConstants.VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VkConstants.VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL:
                stageMask = VkConstants.VK_PIPELINE_STAGE_TRANSFER_BIT;
                accessMask = VkConstants.VK_ACCESS_TRANSFER_WRITE_BIT;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL:
                stageMask = VkConstants.VK_PIPELINE_STAGE_TRANSFER_BIT;
                accessMask = VkConstants.VK_ACCESS_TRANSFER_READ_BIT;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_SHADER_READ_ONLY_OPTIMAL:
                stageMask = VkConstants.VK_PIPELINE_STAGE_FRAGMENT_SHADER_BIT;
                accessMask = VkConstants.VK_ACCESS_SHADER_READ_BIT;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL:
                stageMask = VkConstants.VK_PIPELINE_STAGE_COLOR_ATTACHMENT_OUTPUT_BIT;
                accessMask = VkConstants.VK_ACCESS_COLOR_ATTACHMENT_READ_BIT | VkConstants.VK_ACCESS_COLOR_ATTACHMENT_WRITE_BIT;
                break;
            case VkConstants.VK_IMAGE_LAYOUT_PRESENT_SRC_KHR:
                stageMask = VkConstants.VK_PIPELINE_STAGE_BOTTOM_OF_PIPE_BIT;
                accessMask = 0;
                break;
            default:
                stageMask = VkConstants.VK_PIPELINE_STAGE_TOP_OF_PIPE_BIT;
                accessMask = 0;
                break;
        }
    }

    public static void Check(int result, string operation, VulkanDevice? device = null)
    {
        if (result == VkConstants.VK_SUCCESS) return;
        if (result == VkConstants.VK_ERROR_DEVICE_LOST)
            device?.MarkLost();
        throw new GpuException($"Vulkan {operation} failed (VkResult={result}).");
    }
}
