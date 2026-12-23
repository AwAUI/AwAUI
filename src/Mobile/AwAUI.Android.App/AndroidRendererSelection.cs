using System;

namespace AwAUI.Android;

internal enum AndroidRendererKind
{
    Gles,
    Vulkan,
    Software,
}

/// <summary>Android 内置渲染后端的选择规则。显式提供的渲染器由构建器直接使用。</summary>
internal static class AndroidRendererSelection
{
    public static AndroidRendererKind Select(bool forceSoftware, bool preferVulkan, string? environment)
    {
        string? value = environment?.Trim();
        if (forceSoftware || string.Equals(value, "software", StringComparison.OrdinalIgnoreCase))
            return AndroidRendererKind.Software;
        if (preferVulkan || string.Equals(value, "vulkan", StringComparison.OrdinalIgnoreCase))
            return AndroidRendererKind.Vulkan;
        return AndroidRendererKind.Gles;
    }
}
