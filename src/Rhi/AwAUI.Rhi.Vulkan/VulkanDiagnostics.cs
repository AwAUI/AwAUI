using System;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Rhi.Vulkan.Interop;

namespace AwAUI.Rhi.Vulkan;

/// <summary>
/// 设备与交换链的一次性诊断信息。Android 上写入 logcat（标签 <c>AwAUI</c>），
/// 不经 <c>AndroidAppBuilder</c>、自行创建后端的宿主同样能看到。只在设备创建和交换链（重）建时调用。
/// </summary>
internal static unsafe class VulkanDiagnostics
{
    const int AndroidLogInfo = 4;

    public static bool Enabled => OperatingSystem.IsAndroid();

    public static void Write(string message)
    {
        if (!Enabled) return;
        byte[] tag = Encoding.UTF8.GetBytes("AwAUI\0");
        byte[] text = Encoding.UTF8.GetBytes(message + "\0");
        fixed (byte* pTag = tag)
        fixed (byte* pText = text)
        {
            // 诊断失败不能影响渲染。
            try { AndroidLogWrite(AndroidLogInfo, pTag, pText); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        }
    }

    public static string DescribeDevice(string name, uint vendorId, uint deviceId, uint driverVersion, uint apiVersion)
        => $"Vulkan device: adapter=\"{name}\" vendor=0x{vendorId:X4} device=0x{deviceId:X8} " +
           $"driver={FormatVersion(driverVersion)} (0x{driverVersion:X8}) api={FormatVersion(apiVersion)}";

    public static string DescribeSwapchain(uint imageCount, uint requested, uint minImageCount, uint maxImageCount,
        uint width, uint height, uint vkFormat, uint presentMode, bool directRender)
        => $"Vulkan swapchain: images={imageCount} requested={requested} min={minImageCount} max={maxImageCount} " +
           $"size={width}x{height} format={FormatName(vkFormat)} present={PresentModeName(presentMode)} " +
           $"path={(directRender ? "direct" : "staging")}";

    // driverVersion 的编码由厂商决定；按 Vulkan 的版本布局解读，同时保留原始值。
    internal static string FormatVersion(uint version)
        => $"{(version >> 22) & 0x7F}.{(version >> 12) & 0x3FF}.{version & 0xFFF}";

    static string FormatName(uint format) => format switch
    {
        VkConstants.VK_FORMAT_R8G8B8A8_UNORM => "R8G8B8A8_UNORM",
        VkConstants.VK_FORMAT_B8G8R8A8_UNORM => "B8G8R8A8_UNORM",
        _ => $"VkFormat({format})",
    };

    static string PresentModeName(uint mode) => mode switch
    {
        VkConstants.VK_PRESENT_MODE_IMMEDIATE_KHR => "IMMEDIATE",
        VkConstants.VK_PRESENT_MODE_MAILBOX_KHR => "MAILBOX",
        VkConstants.VK_PRESENT_MODE_FIFO_KHR => "FIFO",
        _ => $"VkPresentModeKHR({mode})",
    };

    [DllImport("liblog.so", EntryPoint = "__android_log_write")]
    static extern int AndroidLogWrite(int priority, byte* tag, byte* text);
}
